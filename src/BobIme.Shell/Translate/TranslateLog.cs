namespace BobIme.Shell.Translate;

/// <summary>
/// 翻译的排查日志：每次截图识别、翻译在 <c>%APPDATA%\BobIme\translate.log</c> 里留几行，和 settings.json 同目录。
/// 只记框选大小、识别/翻译文字长度和摘录、耗时、服务端响应码和错误，绝不记 API Key；
/// 超过上限时旧文件改名成 translate.old.log。写不进去也不影响翻译本身。
/// </summary>
internal static class TranslateLog
{
    internal const long MaxBytes = 256 * 1024;

    public static string FilePath => CredentialFile.PathOf("translate.log");

    public static void Write(string message)
    {
        try
        {
            FileLog.Append(FilePath, MaxBytes, message, DateTime.Now);
        }
        catch (Exception)
        {
            // 日志只是排查用，写不进去不能让翻译跟着坏。
        }
    }

    public static string Clip(string text, int max = 80) => FileLog.Clip(text, max);
}
