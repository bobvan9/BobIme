namespace BobIme.Shell.Speech;

/// <summary>一次麦克风测试的结论：<see cref="Message"/> 直接给人看，<see cref="Detail"/> 留给日志。</summary>
internal sealed record MicrophoneTestResult(string Message, bool Heard, string Detail);

/// <summary>
/// 设置页「测试麦克风」的采集与判定：开麦录一小段，每块 PCM 过一遍 <see cref="VoiceLevel"/>，
/// 攒下音量峰值和平均，收尾时按峰值给一句结论。只开麦收声，不联网、不出字。
/// </summary>
internal sealed class MicrophoneTest : IDisposable
{
    /// <summary>录够这么久就自动收尾，够说一句话。</summary>
    public const int DurationMilliseconds = 3000;

    /// <summary>峰值电平低于它（−40 dBFS）算「听到的声音很小」。</summary>
    public const float QuietLevel = 0.25f;

    private readonly object _gate = new();
    private MicrophoneCapture? _mic;
    private float _lastLevel;
    private float _peakLevel;
    private double _levelSum;
    private long _bytes;
    private int _blocks;
    private MicrophoneTestResult? _result;

    /// <summary>最近一块 PCM 的电平（0–1），界面线程拿它刷电平条。</summary>
    public float Level
    {
        get
        {
            lock (_gate)
            {
                return _lastLevel;
            }
        }
    }

    /// <summary>开麦开始采集；打不开时抛 <see cref="MicrophoneException"/>，消息直接给人看。</summary>
    public void Start()
    {
        var mic = new MicrophoneCapture { Data = (data, length) => Record(data.AsSpan(0, length)) };
        try
        {
            mic.Start();
        }
        catch
        {
            mic.Dispose();
            throw;
        }

        _mic = mic;
    }

    /// <summary>收下一块 PCM：算电平、记峰值。</summary>
    internal void Record(ReadOnlySpan<byte> pcm)
    {
        var level = VoiceLevel.Compute(pcm);
        lock (_gate)
        {
            _lastLevel = level;
            if (level > _peakLevel)
            {
                _peakLevel = level;
            }

            _levelSum += level;
            _bytes += pcm.Length;
            _blocks++;
        }
    }

    /// <summary>停掉采集并给出这次测试的结论；重复调返回同一份结论。</summary>
    public MicrophoneTestResult Finish()
    {
        Dispose();
        if (_result is { } done)
        {
            return done;
        }

        var result = Judge();
        _result = result;
        return result;
    }

    public void Dispose()
    {
        var mic = _mic;
        _mic = null;
        mic?.Dispose();
    }

    private MicrophoneTestResult Judge()
    {
        float peak;
        double sum;
        long bytes;
        int blocks;
        lock (_gate)
        {
            peak = _peakLevel;
            sum = _levelSum;
            bytes = _bytes;
            blocks = _blocks;
        }

        var ms = bytes * 1000 / MicrophoneCapture.BytesPerSecond;
        var avg = blocks > 0 ? sum / blocks : 0;
        var detail = $"录音 {ms} ms，{blocks} 块，{bytes} 字节，音量峰值 {FormatDb(peak)} dBFS、平均 {FormatDb(avg)} dBFS";

        if (blocks == 0)
        {
            return new MicrophoneTestResult(
                "麦克风打开了，但没收到声音数据。请检查系统里选中的麦克风，或换一个输入设备。", false, detail);
        }

        if (peak <= 0f)
        {
            return new MicrophoneTestResult(
                $"没有听到声音（峰值 {FormatDb(peak)} dBFS）。请检查系统里选中的麦克风、输入音量和静音开关。", false, detail);
        }

        if (peak < QuietLevel)
        {
            return new MicrophoneTestResult(
                $"听到的声音很小（峰值 {FormatDb(peak)} dBFS）。请检查系统输入音量，或靠近麦克风再说一次。", false, detail);
        }

        return new MicrophoneTestResult($"听到了声音（峰值 {FormatDb(peak)} dBFS），麦克风正常。", true, detail);
    }

    // 和语音日志里同一个口径：0（低于 −50 dBFS）记成 ≤-50，其余折算回 dBFS 保留一位小数。
    private static string FormatDb(double level) =>
        level <= 0 ? "≤-50" : $"{VoiceLevel.FloorDb + level * (VoiceLevel.CeilDb - VoiceLevel.FloorDb):0.0}";
}
