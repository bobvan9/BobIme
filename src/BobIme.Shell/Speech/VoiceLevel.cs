namespace BobIme.Shell.Speech;

/// <summary>
/// 从 16 bit / 单声道 PCM 算一个 0–1 的音量值给浮层的竖条用：取一窗的 RMS 折成分贝，
/// −50 dB 以下当静音、−10 dB 以上当满格。正常说话落在中间一大段，小声和大声拉得开。
/// </summary>
public static class VoiceLevel
{
    public const float FloorDb = -50f;
    public const float CeilDb = -10f;

    public static float Compute(ReadOnlySpan<byte> pcm)
    {
        var samples = pcm.Length / 2;
        if (samples == 0)
        {
            return 0f;
        }

        double sum = 0;
        for (var i = 0; i < samples; i++)
        {
            var sample = (short)(pcm[i * 2] | (pcm[i * 2 + 1] << 8));
            sum += (double)sample * sample;
        }

        var rms = Math.Sqrt(sum / samples) / 32768.0;
        if (rms <= 0)
        {
            return 0f;
        }

        var db = 20.0 * Math.Log10(rms);
        return (float)Math.Clamp((db - FloorDb) / (CeilDb - FloorDb), 0.0, 1.0);
    }
}
