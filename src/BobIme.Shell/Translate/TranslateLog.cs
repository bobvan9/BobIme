namespace BobIme.Shell.Translate;

/// <summary>
/// 翻译的排查日志：每次截图识别、翻译按天写到 <c>%APPDATA%\BobIme\translate-2026-12-19.log</c>，和 settings.json 同目录。
/// 只记框选大小、识别/翻译文字长度和摘录、耗时、服务端响应码和错误，绝不记 API Key；
/// 单日超过 256 KB 时挪成同日期 .old.log，只保留最近 7 天；写不进去也不影响翻译本身。
/// </summary>
internal static class TranslateLog
{
    internal const long MaxBytes = 256 * 1024;
    internal const int KeepDays = 7;

    private static string BasePath => CredentialFile.PathOf("translate.log");

    public static string FilePathFor(DateTime day) => FileLog.DatedPath(BasePath, day);

    public static void Write(string message)
    {
        try
        {
            FileLog.AppendDated(BasePath, MaxBytes, KeepDays, message, DateTime.Now);
        }
        catch (Exception)
        {
            // 日志只是排查用，写不进去不能让翻译跟着坏。
        }
    }

    public static string Clip(string text, int max = 80) => FileLog.Clip(text, max);
}
