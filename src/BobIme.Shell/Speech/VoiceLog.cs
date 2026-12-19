namespace BobIme.Shell.Speech;

/// <summary>
/// 语音输入的排查日志：每次录音、识别按天写到 <c>%APPDATA%\BobIme\voice-2026-12-19.log</c>，和 settings.json 同目录。
/// 只记模式、音频字节数和音量、耗时、服务端响应摘录和错误，绝不记 API Key；
/// 单日超过 256 KB 时挪成同日期 .old.log，只保留最近 7 天；写不进去也不影响语音本身。
/// </summary>
internal static class VoiceLog
{
    internal const long MaxBytes = 256 * 1024;
    internal const int KeepDays = 7;

    private static string BasePath => CredentialFile.PathOf("voice.log");

    public static string FilePathFor(DateTime day) => FileLog.DatedPath(BasePath, day);

    public static void Write(string message)
    {
        try
        {
            FileLog.AppendDated(BasePath, MaxBytes, KeepDays, message, DateTime.Now);
        }
        catch (Exception)
        {
            // 日志只是排查用，写不进去不能让语音跟着坏。
        }
    }

    public static string Clip(string text, int max = 80) => FileLog.Clip(text, max);

    internal static void Append(string path, string message, DateTime timestamp) => FileLog.Append(path, MaxBytes, message, timestamp);
}
