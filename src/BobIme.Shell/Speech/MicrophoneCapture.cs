using System.Runtime.InteropServices;

namespace BobIme.Shell.Speech;

internal sealed class MicrophoneException : Exception
{
    public MicrophoneException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// 麦克风采集：winmm 的 waveIn 直接出 16 kHz / 16 bit / 单声道 PCM，正好是豆包要的格式，不引第三方音频库。
/// 缓冲区 50 ms 一个，够小才听得出「松手就停」。
/// </summary>
internal sealed class MicrophoneCapture : IDisposable
{
    public const int SampleRate = 16000;
    public const int Channels = 1;
    public const int BitsPerSample = 16;
    public const int BytesPerSecond = SampleRate * Channels * BitsPerSample / 8;

    private const int BufferCount = 6;
    private const int BufferBytes = BytesPerSecond / 20; // 50 ms = 1600 字节
    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint WhdrDone = 0x1;
    private const uint WhdrPrepared = 0x2;
    private static readonly int HeaderSize = Marshal.SizeOf<WaveHeader>();

    private readonly nint[] _headers = new nint[BufferCount];
    private readonly nint[] _buffers = new nint[BufferCount];
    private readonly byte[] _copy = new byte[BufferBytes];
    private readonly ManualResetEventSlim _stopped = new(false);
    private nint _wave;
    private bool _prepared;
    private bool _disposed;
    private volatile bool _stopRequested;
    private Thread? _thread;

    /// <summary>每 50 ms 左右回调一次，参数是复用的同一块缓冲区，订阅方要马上拷走。</summary>
    public Action<byte[], int>? Data { get; init; }

    /// <summary>
    /// 本机有没有录音输入设备；没有的话 <see cref="MicrophoneCapture"/> 构造必然失败，语音输入也不能启用。
    /// 每按一个键刷状态都会问一遍，所以结果缓存几秒：插拔麦克风本来就是人手上的动作，
    /// 差这几秒看不出来，省掉的是一天下来几万次设备枚举。
    /// </summary>
    public static bool HasDevice
    {
        get
        {
            var now = Environment.TickCount64;
            if (now - _deviceCheckedAt > DeviceCacheMs)
            {
                _deviceSeen = WaveInGetNumDevs() > 0;
                _deviceCheckedAt = now;
            }

            return _deviceSeen;
        }
    }

    private const long DeviceCacheMs = 3000;

    // 初值故意摆在「很久以前」：第一次问必须真去枚举，不能因为开机不久就答「没有麦克风」。
    private static long _deviceCheckedAt = -DeviceCacheMs - 1;
    private static bool _deviceSeen;

    public MicrophoneCapture()
    {
        var format = new WaveFormatEx
        {
            FormatTag = 1, // PCM
            Channels = Channels,
            SamplesPerSec = SampleRate,
            AvgBytesPerSec = BytesPerSecond,
            BlockAlign = (ushort)(BitsPerSample / 8 * Channels),
            BitsPerSample = BitsPerSample,
            Size = 0,
        };
        var result = WaveInOpen(out _wave, WaveMapper, ref format, 0, 0, 0);
        if (result != 0)
        {
            throw new MicrophoneException(result switch
            {
                2 or 6 => "电脑上没有找到麦克风",
                3 or 4 => "麦克风被别的程序占着，或者系统不让用麦克风",
                32 => "麦克风不支持 16 kHz 录音格式",
                _ => $"打不开麦克风（错误码 {result}）",
            });
        }

        try
        {
            for (var i = 0; i < BufferCount; i++)
            {
                _buffers[i] = Marshal.AllocHGlobal(BufferBytes);
                _headers[i] = Marshal.AllocHGlobal(HeaderSize);
                Marshal.StructureToPtr(new WaveHeader { Data = _buffers[i], Length = BufferBytes }, _headers[i], false);
                Check(WaveInPrepareHeader(_wave, _headers[i], (uint)HeaderSize));
            }

            _prepared = true;
        }
        catch
        {
            Release();
            throw;
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            for (var i = 0; i < BufferCount; i++)
            {
                Check(WaveInAddBuffer(_wave, _headers[i], (uint)HeaderSize));
            }

            Check(WaveInStart(_wave));
        }
        catch
        {
            WaveInStop(_wave);
            WaveInReset(_wave);
            throw;
        }

        _thread = new Thread(Pump) { IsBackground = true, Name = "BobIme.Mic" };
        _thread.Start();
    }

    /// <summary>停采并等采集线程把最后几十毫秒交完；之后再读订阅方攒的数据就是完整的。</summary>
    public void Stop()
    {
        if (_thread is null)
        {
            return;
        }

        _stopRequested = true;
        _stopped.Wait(4000);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        // 线程卡死时宁可漏这几块内存也别在它还在用时释放，进程退出自会收回。
        if (_thread is { IsAlive: true })
        {
            return;
        }

        Release();
    }

    // 采集线程：隔几毫秒扫一遍六个缓冲区，谁录满了就交出去再加回队列；停采后 reset 把余下的全部排空。
    private void Pump()
    {
        try
        {
            while (!_stopRequested)
            {
                var any = false;
                for (var i = 0; i < BufferCount; i++)
                {
                    var header = Marshal.PtrToStructure<WaveHeader>(_headers[i]);
                    if ((header.Flags & WhdrDone) == 0)
                    {
                        continue;
                    }

                    any = true;
                    Deliver(header);
                    header.BytesRecorded = 0;
                    header.Flags = WhdrPrepared;
                    Marshal.StructureToPtr(header, _headers[i], false);
                    if (WaveInAddBuffer(_wave, _headers[i], (uint)HeaderSize) != 0)
                    {
                        return;
                    }
                }

                if (!any)
                {
                    Thread.Sleep(8);
                }
            }

            WaveInStop(_wave);
            WaveInReset(_wave);
            for (var i = 0; i < BufferCount; i++)
            {
                var header = Marshal.PtrToStructure<WaveHeader>(_headers[i]);
                if ((header.Flags & WhdrDone) != 0)
                {
                    Deliver(header);
                }
            }
        }
        catch (Exception)
        {
            // 后台线程没人接异常：出错就安静收尾，管理器那边等不到数据自然结束。
        }
        finally
        {
            _stopped.Set();
        }
    }

    private void Deliver(WaveHeader header)
    {
        if (header.BytesRecorded == 0 || Data is null)
        {
            return;
        }

        var length = (int)Math.Min(header.BytesRecorded, BufferBytes);
        Marshal.Copy(header.Data, _copy, 0, length);
        Data(_copy, length);
    }

    private static void Check(int result)
    {
        if (result != 0)
        {
            throw new MicrophoneException($"麦克风录音没启动起来（错误码 {result}）");
        }
    }

    private void Release()
    {
        if (_wave != 0)
        {
            if (_prepared)
            {
                for (var i = 0; i < BufferCount; i++)
                {
                    if (_headers[i] != 0)
                    {
                        WaveInUnprepareHeader(_wave, _headers[i], (uint)HeaderSize);
                    }
                }
            }

            WaveInClose(_wave);
            _wave = 0;
        }

        for (var i = 0; i < BufferCount; i++)
        {
            if (_headers[i] != 0)
            {
                Marshal.FreeHGlobal(_headers[i]);
                _headers[i] = 0;
            }

            if (_buffers[i] != 0)
            {
                Marshal.FreeHGlobal(_buffers[i]);
                _buffers[i] = 0;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public nint Data;
        public uint Length;
        public uint BytesRecorded;
        public nint User;
        public uint Flags;
        public uint Loops;
        public nint Next;
        public nint Reserved;
    }

    [DllImport("winmm.dll", EntryPoint = "waveInGetNumDevs")]
    private static extern uint WaveInGetNumDevs();

    [DllImport("winmm.dll", EntryPoint = "waveInOpen")]
    private static extern int WaveInOpen(out nint hwi, uint deviceId, ref WaveFormatEx format, nint callback, nint instance, uint flags);

    [DllImport("winmm.dll", EntryPoint = "waveInPrepareHeader")]
    private static extern int WaveInPrepareHeader(nint hwi, nint header, uint size);

    [DllImport("winmm.dll", EntryPoint = "waveInUnprepareHeader")]
    private static extern int WaveInUnprepareHeader(nint hwi, nint header, uint size);

    [DllImport("winmm.dll", EntryPoint = "waveInAddBuffer")]
    private static extern int WaveInAddBuffer(nint hwi, nint header, uint size);

    [DllImport("winmm.dll", EntryPoint = "waveInStart")]
    private static extern int WaveInStart(nint hwi);

    [DllImport("winmm.dll", EntryPoint = "waveInStop")]
    private static extern int WaveInStop(nint hwi);

    [DllImport("winmm.dll", EntryPoint = "waveInReset")]
    private static extern int WaveInReset(nint hwi);

    [DllImport("winmm.dll", EntryPoint = "waveInClose")]
    private static extern int WaveInClose(nint hwi);
}
