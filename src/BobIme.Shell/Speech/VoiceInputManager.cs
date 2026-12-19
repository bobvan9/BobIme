using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using BobIme.Shell.Interop;

namespace BobIme.Shell.Speech;

/// <summary>
/// 语音输入的总调度：触发键状态机在钩子线程里跑，真正干活（开麦、连豆包、上屏）全部回到界面线程。
/// 一次「说话」是一个 <see cref="Session"/>；取消、切前台、打开设置、停用输入法都走同一个收尾口。
/// 两个出字方式：
/// <list type="bullet">
/// <item>整句（Whole）：说完松手，把整段音频交给一句话识别接口，一次拿全文再上屏。</item>
/// <item>边说边出（Live）：录音边往实时识别接口送，定稿的句子（definite）一到就上屏；
/// 按住说话档在松手前不上屏，只把已定的句子记着，松手时一起送。</item>
/// </list>
/// </summary>
internal sealed class VoiceInputManager : IDisposable
{
    private const int ChunkBytes = 6400;      // 200 ms 的 16 kHz / 16 bit 单声道 PCM
    private const int MinWholeBytes = 3200;   // 不到 100 ms 当没说话
    private const int MaxWholeSeconds = 60;   // 一句话识别一次最多约 60 秒
    private const int MaxLiveSeconds = 300;   // 实时识别挂太久也不像话，五分钟兜底
    private const int FlushRetryMs = 30;
    private const int FlushMaxTries = 80;     // 约 2.4 秒还松不开手就硬送，不无限等

    private static readonly int[] ModifierVks = [0x10, 0x11, 0x12, 0x5B, 0x5C];

    private readonly Action<Action> _post;
    private readonly Action<string> _commit;
    private readonly VoiceHotkey _hotkey = new();
    private readonly MissedKeyUpProbe _missedKeyUp = new();
    private readonly VoiceOverlayForm _overlay;
    private readonly System.Windows.Forms.Timer _flushTimer;
    private readonly StringBuilder _pendingText = new();

    private bool _enabled;
    private VoiceTriggerMode _triggerMode = VoiceTriggerMode.Hold;
    private VoiceOutputMode _outputMode = VoiceOutputMode.Whole;
    private bool _smooth;
    private string _resourceId = AppSettings.DefaultVoiceResourceId;
    private string _apiKey = "";
    private Session? _session;
    private int _flushTries;
    private bool _disposed;

    private sealed class Session
    {
        public bool Live;
        public bool HoldMode;
        public string Endpoint = "";
        public string RequestJson = "";
        public string ApiKey = "";
        public string ResourceId = "";
        public CancellationTokenSource Cts = new();
        public TaskCompletionSource StopSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public MicrophoneCapture? Mic;
        public Channel<byte[]>? Audio;
        public MemoryStream? Recorded;
        public readonly object RecordedGate = new();
        public volatile bool StopRequested;

        // 实时模式的结果累计，只在界面线程读写。
        public int Definites;
        public int CommittedChars;
        public readonly StringBuilder Pending = new();
        public string Draft = "";
        public bool UtteranceSeen;
        public string Fallback = "";

        // 录音统计：抓音线程累计，停麦后界面线程读出来写日志。
        public long Bytes;
        public int Blocks;
        public float PeakLevel;
        public double LevelSum;
    }

    /// <param name="post">把活儿派回界面线程；钩子回调里只调它，不直接碰窗口。</param>
    /// <param name="commit">把识别好的文字送进当前前台窗口。</param>
    public VoiceInputManager(Action<Action> post, Action<string> commit)
    {
        _post = post;
        _commit = commit;
        _overlay = new VoiceOverlayForm();
        _flushTimer = new System.Windows.Forms.Timer { Interval = FlushRetryMs };
        _flushTimer.Tick += (_, _) => FlushCommit();
    }

    /// <summary>界面线程调用：把设置页或启动时读到的值接上。关掉开关就把正在录的那次取消。</summary>
    public void Configure(AppSettings settings, string apiKey)
    {
        _apiKey = apiKey?.Trim() ?? "";
        // 没麦克风或没填 Key 时设置页和托盘都不让勾；这里再兜一道，配置里带着 true 也不算启用。
        _enabled = settings.VoiceEnabled && VoiceAvailability.CanEnable(MicrophoneCapture.HasDevice, _apiKey);
        _triggerMode = settings.VoiceTriggerMode;
        _outputMode = settings.VoiceOutputMode;
        _smooth = settings.VoiceSmooth;
        _resourceId = settings.VoiceResourceId;
        _hotkey.Reset();
        _missedKeyUp.Reset();
        _hotkey.Mode = _triggerMode;
        _hotkey.Trigger = _enabled ? settings.VoiceTrigger : KeyBinding.None;
        if (!_enabled)
        {
            CancelSession("语音开关已关闭");
        }
    }

    /// <summary>当前触发键是不是「Alt 不带 Ctrl」组合键；钩子据此决定是否先把物理 Alt 扣住。</summary>
    internal bool UsesPlainAltTrigger => _hotkey.Trigger.IsPlainAltCombo;

    internal bool UsesShiftedPlainAltTrigger => _hotkey.Trigger.IsShiftedPlainAltCombo;

    /// <summary>钩子线程调用：返回 true 表示这个 keydown 被语音吞掉，不再传下去。</summary>
    public bool OnKeyDown(KeyEvent key)
    {
        var trigger = _hotkey.Trigger;
        var triggerKey = !trigger.IsNone && key.Vk == trigger.Vk;
        var missedUp = triggerKey && _missedKeyUp.OnDown(Environment.TickCount64);
        var result = _hotkey.OnKeyDown(key);
        if (missedUp && result is { Consume: true, Action: VoiceHotkeyAction.None })
        {
            // 按下被吞掉却没开始，正是「第一下按了没反应」的样子：上一次的抬起没传到钩子，状态机还挂着等抬起的记号。
            // 钩子回调里不碰文件，派回界面线程记一行。
            var vk = key.Vk;
            _post(() => VoiceLog.Write($"触发键(vk 0x{vk:X2})按下被吞掉但没开始：热键停在『等它抬起』的旧状态，上一次抬起多半没传到钩子"));
        }

        Dispatch(result.Action);
        return result.Consume;
    }

    /// <summary>钩子线程调用；抬起的 keyup 吞不吞由钩子按「有没有吞过 keydown」自己处理。</summary>
    public void OnKeyUp(KeyEvent key)
    {
        var trigger = _hotkey.Trigger;
        if (!trigger.IsNone && key.Vk == trigger.Vk)
        {
            _missedKeyUp.OnUp();
        }

        Dispatch(_hotkey.OnKeyUp(key).Action);
    }

    /// <summary>界面线程调用：当前有没有一段录音或识别还没收尾；需要附带排查详情时才读窗口信息。</summary>
    public bool HasSession => _session is not null;

    /// <summary>界面线程调用：取消正在进行的那次录音（切走窗口、打开设置、停用输入法、退出）；reason 只进日志，
    /// detail 非空时附在 reason 后面的括号里。</summary>
    public void Cancel(string reason, string? detail = null)
    {
        _hotkey.Abort();
        CancelSession(reason, detail);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _hotkey.Reset();
        CancelSession("程序退出");
        _flushTimer.Stop();
        _flushTimer.Dispose();
        _pendingText.Clear();
        _overlay.Dispose();
    }

    private void Dispatch(VoiceHotkeyAction action)
    {
        switch (action)
        {
            case VoiceHotkeyAction.Start:
                _post(BeginSession);
                break;
            case VoiceHotkeyAction.Stop:
                _post(RequestStop);
                break;
            case VoiceHotkeyAction.Cancel:
                _post(() => CancelSession("触发键取消"));
                break;
        }
    }

    private void BeginSession()
    {
        if (_disposed || !_enabled || _session is not null)
        {
            VoiceLog.Write($"开始被跳过：{BeginSkipReason()}");
            return;
        }

        var live = _outputMode == VoiceOutputMode.Live;
        var hold = _triggerMode == VoiceTriggerMode.Hold;
        var session = new Session
        {
            Live = live,
            HoldMode = hold,
            Endpoint = live ? DoubaoAsrSession.LiveEndpoint : DoubaoAsrSession.WholeEndpoint,
            RequestJson = AsrProtocol.BuildRequestJson(live, _smooth),
            ApiKey = _apiKey,
            ResourceId = _resourceId,
        };

        Action<byte[], int> onData;
        if (live)
        {
            var audio = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            session.Audio = audio;
            var writer = audio.Writer;
            onData = (data, length) =>
            {
                writer.TryWrite(data[..length]);
                ReportLevel(session, data, length);
            };
        }
        else
        {
            var recorded = new MemoryStream();
            session.Recorded = recorded;
            var gate = session.RecordedGate;
            onData = (data, length) =>
            {
                lock (gate)
                {
                    recorded.Write(data, 0, length);
                }

                ReportLevel(session, data, length);
            };
        }

        VoiceLog.Write($"开始：{(live ? "边说边出" : "整句")} / {(hold ? "按住说话" : "按一下开始")} / 顺滑{(_smooth ? "开" : "关")}，资源 {_resourceId}，API Key {_apiKey.Length} 字符");
        MicrophoneCapture? mic = null;
        try
        {
            // 没有麦克风时构造函数就抛（waveInOpen 找不到设备），采集器要在同一个兜底里建。
            mic = new MicrophoneCapture { Data = onData };
            mic.Start();
        }
        catch (MicrophoneException ex)
        {
            mic?.Dispose();
            VoiceLog.Write($"麦克风打不开：{ex.Message}");
            _overlay.ShowNotice(ex.Message);
            return;
        }

        session.Mic = mic;
        _session = session;
        _overlay.ShowListening(hold ? "松开结束，Esc 取消" : "再按一次结束，Esc 取消");
        if (live)
        {
            _ = RunLiveAsync(session);
        }
        else
        {
            _ = RunWholeAsync(session);
        }
    }

    // 排查用：触发键确实要求开始了，但这次开始没走到开麦，记下卡在哪一道闸门上。
    private string BeginSkipReason()
    {
        if (_disposed)
        {
            return "程序正在退出";
        }

        if (!_enabled)
        {
            var blocked = VoiceAvailability.BlockReason(MicrophoneCapture.HasDevice, _apiKey);
            return blocked.Length > 0 ? $"语音未启用（{blocked}）" : "语音未启用（设置里的开关是关的）";
        }

        return "上一段还没收尾（正在录音或识别）";
    }

    // 麦克风线程每 50 ms 交一块：顺手算个音量派回界面线程，浮层的竖条跟着声音高低走。
    // 派回去时核对会话还是当前这一次，上一段录音迟到的音量别画到新会话上。
    private void ReportLevel(Session s, byte[] data, int length)
    {
        var level = VoiceLevel.Compute(data.AsSpan(0, length));
        s.Blocks++;
        s.Bytes += length;
        if (level > s.PeakLevel)
        {
            s.PeakLevel = level;
        }

        s.LevelSum += level;
        _post(() =>
        {
            if (ReferenceEquals(_session, s))
            {
                _overlay.SetLevel(level);
            }
        });
    }

    private void RequestStop()
    {
        var s = _session;
        if (s is null)
        {
            return;
        }

        s.StopRequested = true;
        s.StopSignal.TrySetResult();
    }

    private void CancelSession(string reason, string? detail = null)
    {
        var s = _session;
        if (s is null)
        {
            return;
        }

        VoiceLog.Write(detail is null ? $"取消：{reason}" : $"取消：{reason}（{detail}）");
        // 先摘掉会话：紧接着再来的一段新录音不用等旧会话的收尾跑完。
        _session = null;
        _overlay.HideOverlay();
        s.Cts.Cancel();
        s.StopSignal.TrySetResult();
    }

    private void Finish(Session s)
    {
        if (ReferenceEquals(_session, s))
        {
            _session = null;
        }

        s.Mic?.Dispose();
        VoiceLog.Write($"录音结束：{DescribeRecording(s)}");
        s.Recorded?.Dispose();
    }

    private static string DescribeRecording(Session s)
    {
        var ms = s.Bytes * 1000 / MicrophoneCapture.BytesPerSecond;
        var avg = s.Blocks > 0 ? s.LevelSum / s.Blocks : 0;
        return $"字节 {s.Bytes}（{ms} ms），{s.Blocks} 块，音量峰值 {FormatDb(s.PeakLevel)} dBFS、平均 {FormatDb(avg)} dBFS";
    }

    // 音量值 0–1 是 VoiceLevel 把 −50 dBFS～−10 dBFS 线性映射出来的；0 表示低于 −50 dBFS。
    private static string FormatDb(double level) =>
        level <= 0 ? "≤-50" : $"{VoiceLevel.FloorDb + level * (VoiceLevel.CeilDb - VoiceLevel.FloorDb):0.0}";

    // ---- 整句识别 ----

    private async Task RunWholeAsync(Session s)
    {
        try
        {
            var cap = Task.Delay(TimeSpan.FromSeconds(MaxWholeSeconds), s.Cts.Token);
            await Task.WhenAny(s.StopSignal.Task, cap).ConfigureAwait(true);
            s.Cts.Token.ThrowIfCancellationRequested();
            if (cap.IsCompleted)
            {
                // 到点自动收尾：触发键还按着的话把状态机复位，免得下一次按键被当成「结束」。
                _hotkey.Abort();
            }

            s.Mic?.Stop();
            byte[] pcm;
            lock (s.RecordedGate)
            {
                pcm = s.Recorded?.ToArray() ?? [];
            }

            if (pcm.Length < MinWholeBytes)
            {
                VoiceLog.Write($"整句跳过：录音只有 {pcm.Length} 字节");
                _overlay.ShowNotice("说话时间太短，没有录到声音");
                return;
            }

            _overlay.ShowWorking("");
            var watch = Stopwatch.StartNew();
            var text = await RecognizeWholeAsync(s, pcm).ConfigureAwait(true);
            if (text.Length == 0)
            {
                VoiceLog.Write($"整句结果为空：识别耗时 {watch.ElapsedMilliseconds} ms（界面提示「没有听清」）");
                _overlay.ShowNotice("没有听清，请再说一次");
                return;
            }

            VoiceLog.Write($"整句识别完成：耗时 {watch.ElapsedMilliseconds} ms，{text.Length} 字");
            Commit(text);
            _overlay.HideOverlay();
        }
        catch (OperationCanceledException)
        {
            // 取消（Esc / 切走 / 停用）不弹提示：取消来源已经在 CancelSession 记过日志，浮层也收了。
        }
        catch (AsrException ex)
        {
            VoiceLog.Write($"整句识别出错：code={ex.Code} {ex.Message}");
            _overlay.ShowNotice(ex.Message);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or HttpRequestException)
        {
            VoiceLog.Write($"整句识别网络错误：{ex.GetType().Name} {ex.Message}");
            _overlay.ShowNotice("连不上豆包语音服务，请检查网络");
        }
        finally
        {
            Finish(s);
        }
    }

    // 一句话识别：先连上，把整段音频按 200 ms 一包送完，最后一包标结束，然后一直收到帧头标了最后一包。
    private static async Task<string> RecognizeWholeAsync(Session s, byte[] pcm)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(s.Cts.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        var watch = Stopwatch.StartNew();
        try
        {
            await using var asr = await DoubaoAsrSession.ConnectAsync(
                s.Endpoint, s.ApiKey, s.ResourceId, s.RequestJson, ct).ConfigureAwait(true);
            VoiceLog.Write($"整句识别：已连上（{watch.ElapsedMilliseconds} ms），发送 {pcm.Length} 字节（{(pcm.Length + ChunkBytes - 1) / ChunkBytes} 包）");
            var send = Task.Run(async () =>
            {
                for (var offset = 0; offset < pcm.Length; offset += ChunkBytes)
                {
                    var length = Math.Min(ChunkBytes, pcm.Length - offset);
                    var last = offset + length >= pcm.Length;
                    await asr.SendAudioAsync(pcm.AsMemory(offset, length), last, ct).ConfigureAwait(false);
                }
            }, ct);

            var text = "";
            var frames = 0;
            try
            {
                while (true)
                {
                    var update = await asr.ReceiveAsync(ct).ConfigureAwait(true);
                    if (update is null)
                    {
                        VoiceLog.Write($"整句识别：服务端关了连接（已收 {frames} 帧，没等到最后一包）");
                        break;
                    }

                    frames++;
                    VoiceLog.Write($"整句识别响应 第 {frames} 帧：文本 {update.Text.Length} 字，分句 {update.Utterances.Count} 个，最后一包={(update.IsLast ? "是" : "否")}「{VoiceLog.Clip(update.Text)}」");
                    if (update.Text.Length > 0)
                    {
                        text = update.Text;
                    }

                    if (update.IsLast)
                    {
                        break;
                    }
                }

                await send.ConfigureAwait(true);
            }
            catch
            {
                timeout.Cancel();
                Observe(send);
                throw;
            }

            return text.Trim();
        }
        catch (OperationCanceledException) when (!s.Cts.IsCancellationRequested)
        {
            VoiceLog.Write($"整句识别：超时（{watch.ElapsedMilliseconds} ms）");
            throw new AsrException(0, "识别超时了，请稍后再试");
        }
    }

    // ---- 边说边出（实时识别） ----

    private async Task RunLiveAsync(Session s)
    {
        DoubaoAsrSession? asr = null;
        CancellationTokenSource? receiveCts = null;
        Task? receiveTask = null;
        Task? sendTask = null;
        Task? pump = null;
        var watch = Stopwatch.StartNew();
        try
        {
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(s.Cts.Token))
            {
                connectCts.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    asr = await DoubaoAsrSession.ConnectAsync(
                        s.Endpoint, s.ApiKey, s.ResourceId, s.RequestJson, connectCts.Token).ConfigureAwait(true);
                }
                catch (OperationCanceledException) when (!s.Cts.IsCancellationRequested)
                {
                    VoiceLog.Write("实时识别：连接超时（10 秒）");
                    throw new AsrException(0, "连接豆包语音超时了，请稍后再试");
                }
            }

            VoiceLog.Write($"实时识别：已连上（{watch.ElapsedMilliseconds} ms）");
            var updates = Channel.CreateUnbounded<AsrUpdate?>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            receiveCts = CancellationTokenSource.CreateLinkedTokenSource(s.Cts.Token);
            var session = asr;
            var receiveToken = receiveCts.Token;
            receiveTask = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var update = await session.ReceiveAsync(receiveToken).ConfigureAwait(false);
                        await updates.Writer.WriteAsync(update, receiveToken).ConfigureAwait(false);
                        if (update is null || update.IsLast)
                        {
                            break;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    updates.Writer.TryComplete(ex);
                    return;
                }

                updates.Writer.TryComplete();
            });

            pump = PumpLiveAsync(s, updates.Reader);
            sendTask = SendLiveAsync(s, session);

            var cap = Task.Delay(TimeSpan.FromSeconds(MaxLiveSeconds), s.Cts.Token);
            await Task.WhenAny(s.StopSignal.Task, cap, pump).ConfigureAwait(true);
            s.Cts.Token.ThrowIfCancellationRequested();
            if (cap.IsCompleted)
            {
                VoiceLog.Write("实时识别：到了 5 分钟上限，自动收尾");
                _hotkey.Abort();
            }

            if (pump.IsCompleted)
            {
                // 服务端先收了尾（或出了错）：直接按结果走，不用再关麦送尾包。
                VoiceLog.Write("实时识别：服务端先收尾");
                await pump.ConfigureAwait(true);
                s.StopRequested = true;
                FinishLive(s);
                _overlay.HideOverlay();
                return;
            }

            // 收尾：还没送出的定稿句子先送掉，浮层改成「正在识别…」，再关麦把余下的音频送完。
            s.StopRequested = true;
            TryFlush(s);
            _overlay.ShowWorking(LiveDisplay(s));
            s.Mic?.Stop();
            s.Audio?.Writer.TryComplete();
            var sent = await Task.WhenAny(sendTask, Task.Delay(TimeSpan.FromSeconds(5), s.Cts.Token)).ConfigureAwait(true);
            if (sent != sendTask)
            {
                // 发送卡住了（多半连接已经坏掉）：掐掉接收那一路，让下面的收尾走完。
                VoiceLog.Write("实时识别：音频发送卡住（5 秒），掐掉接收");
                receiveCts.Cancel();
                Observe(sendTask);
            }
            else
            {
                await sendTask.ConfigureAwait(true);
            }

            var tail = await Task.WhenAny(pump, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(true);
            if (tail != pump)
            {
                // 最后一句迟迟不回：不无限等，已经定稿的句子照样上屏。
                VoiceLog.Write("实时识别：最后一句等了 10 秒没回，直接收尾");
                receiveCts.Cancel();
                try
                {
                    await pump.ConfigureAwait(true);
                }
                catch (Exception)
                {
                    // 已经放弃等结果了，迟到的错误不再弹给用户。
                }
            }
            else
            {
                await pump.ConfigureAwait(true);
            }

            s.Cts.Token.ThrowIfCancellationRequested();
            FinishLive(s);
            _overlay.HideOverlay();
        }
        catch (OperationCanceledException)
        {
        }
        catch (AsrException ex)
        {
            VoiceLog.Write($"实时识别出错：code={ex.Code} {ex.Message}");
            FlushBeforeError(s);
            _overlay.ShowNotice(ex.Message);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or HttpRequestException)
        {
            VoiceLog.Write($"实时识别网络错误：{ex.GetType().Name} {ex.Message}");
            FlushBeforeError(s);
            _overlay.ShowNotice("连不上豆包语音服务，请检查网络");
        }
        finally
        {
            receiveCts?.Cancel();
            s.Audio?.Writer.TryComplete();
            if (asr is not null)
            {
                try
                {
                    await asr.DisposeAsync().ConfigureAwait(true);
                }
                catch (Exception)
                {
                }
            }

            if (receiveTask is not null)
            {
                Observe(receiveTask);
            }

            if (sendTask is not null)
            {
                Observe(sendTask);
            }

            if (pump is not null)
            {
                Observe(pump);
            }

            Finish(s);
        }
    }

    // 界面线程上的消费循环：把接收线程解出来的每一帧累计进会话，并刷新浮层。
    private async Task PumpLiveAsync(Session s, ChannelReader<AsrUpdate?> reader)
    {
        var frames = 0;
        await foreach (var update in reader.ReadAllAsync(s.Cts.Token).ConfigureAwait(true))
        {
            if (update is null)
            {
                VoiceLog.Write($"实时识别：服务端关了连接（已收 {frames} 帧）");
                break;
            }

            frames++;
            VoiceLog.Write($"实时识别响应 第 {frames} 帧：文本 {update.Text.Length} 字，分句 {update.Utterances.Count} 个，最后一包={(update.IsLast ? "是" : "否")}「{VoiceLog.Clip(update.Text)}」");
            ApplyLiveUpdate(s, update);
            if (update.IsLast)
            {
                break;
            }
        }
    }

    // 后台发送循环：把 50 ms 的采集块攒成 200 ms 一包送；通道收完时把半包当最后一包送出去。
    private static async Task SendLiveAsync(Session s, DoubaoAsrSession asr)
    {
        var chunk = new byte[ChunkBytes];
        var used = 0;
        var packets = 0;
        await foreach (var data in s.Audio!.Reader.ReadAllAsync(s.Cts.Token).ConfigureAwait(false))
        {
            var offset = 0;
            while (offset < data.Length)
            {
                var take = Math.Min(ChunkBytes - used, data.Length - offset);
                Buffer.BlockCopy(data, offset, chunk, used, take);
                used += take;
                offset += take;
                if (used == ChunkBytes)
                {
                    await asr.SendAudioAsync(chunk, last: false, s.Cts.Token).ConfigureAwait(false);
                    packets++;
                    used = 0;
                }
            }
        }

        await asr.SendAudioAsync(chunk.AsMemory(0, used), last: true, s.Cts.Token).ConfigureAwait(false);
        VoiceLog.Write($"实时识别：音频发送完毕，整包 {packets} 个 + 尾包 {used} 字节");
    }

    private void ApplyLiveUpdate(Session s, AsrUpdate update)
    {
        if (update.Utterances.Count > 0)
        {
            s.UtteranceSeen = true;
            var list = update.Utterances;
            var definite = 0;
            while (definite < list.Count && list[definite].Definite)
            {
                definite++;
            }

            if (definite > s.Definites)
            {
                for (var i = s.Definites; i < definite && i < list.Count; i++)
                {
                    s.Pending.Append(list[i].Text);
                }

                s.Definites = definite;
                TryFlush(s);
            }

            var draft = new StringBuilder();
            for (var i = s.Definites; i < list.Count; i++)
            {
                draft.Append(list[i].Text);
            }

            s.Draft = draft.ToString();
        }
        else if (update.Text.Length > 0)
        {
            // 服务端没给分句（或这一帧只带全文）就退回整段文本。
            s.Fallback = update.Text;
        }

        UpdateLiveOverlay(s);
    }

    private static string LiveDisplay(Session s)
    {
        if (!s.UtteranceSeen)
        {
            return s.Fallback;
        }

        var text = new StringBuilder();
        // 按住说话档在松手前定稿的句子还没上屏，浮层里要接着显示；
        // 按一下开始档定稿即上屏，浮层只留还没定稿的那半句。
        if (s.HoldMode && !s.StopRequested)
        {
            text.Append(s.Pending);
        }

        text.Append(s.Draft);
        return text.ToString();
    }

    private void UpdateLiveOverlay(Session s)
    {
        var text = LiveDisplay(s);
        if (s.StopRequested)
        {
            _overlay.ShowWorking(text);
        }
        else
        {
            _overlay.SetText(text);
        }
    }

    private void TryFlush(Session s)
    {
        if (s.Pending.Length == 0)
        {
            return;
        }

        if (s.HoldMode && !s.StopRequested)
        {
            // 按住说话档在整个说话期间都不往目标窗口送字：触发键还按着，送了也会被当成组合键。
            return;
        }

        var text = s.Pending.ToString();
        s.Pending.Clear();
        s.CommittedChars += text.Length;
        Commit(text);
    }

    private void FinishLive(Session s)
    {
        s.StopRequested = true;
        TryFlush(s);
        if (s.Draft.Length > 0)
        {
            var draft = s.Draft;
            s.Draft = "";
            s.CommittedChars += draft.Length;
            Commit(draft);
        }
        else if (!s.UtteranceSeen && s.Fallback.Length > 0)
        {
            var fallback = s.Fallback;
            s.Fallback = "";
            s.CommittedChars += fallback.Length;
            Commit(fallback);
        }

        VoiceLog.Write($"实时识别结束：共上屏 {s.CommittedChars} 字（定稿句 {s.Definites} 个，收到分句={(s.UtteranceSeen ? "是" : "否")}）");
    }

    // 出错时把已经定稿的句子照常送出去，别让说了一半的话白说。
    private void FlushBeforeError(Session s)
    {
        s.StopRequested = true;
        TryFlush(s);
    }

    // ---- 上屏 ----

    /// <summary>把识别出来的文字送进前台窗口；修饰键还按着就等一下，免得跟 Ctrl 拼成快捷键。</summary>
    private void Commit(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        VoiceLog.Write($"上屏：{text.Length} 字「{VoiceLog.Clip(text)}」");
        _pendingText.Append(text);
        FlushCommit();
    }

    private void FlushCommit()
    {
        if (_pendingText.Length == 0)
        {
            _flushTimer.Stop();
            _flushTries = 0;
            return;
        }

        if (ModifiersDown() && _flushTries < FlushMaxTries)
        {
            _flushTries++;
            if (!_flushTimer.Enabled)
            {
                _flushTimer.Start();
            }

            return;
        }

        var text = _pendingText.ToString();
        _pendingText.Clear();
        _flushTries = 0;
        _flushTimer.Stop();
        _commit(text);
    }

    private static bool ModifiersDown()
    {
        foreach (var vk in ModifierVks)
        {
            if ((Native.GetAsyncKeyState(vk) & 0x8000) != 0)
            {
                return true;
            }
        }

        return false;
    }

    // 后台的 Task 没人 await：异常要主动看一眼，别留给终结器。
    private static void Observe(Task task) =>
        _ = task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
