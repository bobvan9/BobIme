using System.Text;

namespace BobIme.Shell.Speech;

/// <summary>
/// 语音输入的排查日志：每次录音、识别在 <c>%APPDATA%\BobIme\voice.log</c> 里留几行，和 settings.json 同目录。
/// 只记模式、音频字节数和音量、耗时、服务端响应摘录和错误，绝不记 API Key；
/// 超过上限时旧文件改名成 voice.old.log。写不进去也不影响语音本身。
/// </summary>
internal static class VoiceLog
{
    internal const long MaxBytes = 256 * 1024;
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BobIme", "voice.log");

    public static void Write(string message)
    {
        try
        {
            Append(FilePath, message, DateTime.Now);
        }
        catch (Exception)
        {
            // 日志只是排查用，写不进去不能让语音跟着坏。
        }
    }

    /// <summary>识别文本只留一小段进日志，长句别把一行撑爆。</summary>
    public static string Clip(string text, int max = 80)
    {
        text = text.ReplaceLineEndings(" ");
        return text.Length <= max ? text : text[..max] + "…";
    }

    internal static void Append(string path, string message, DateTime timestamp)
    {
        lock (Gate)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var info = new FileInfo(path);
            if (info.Exists && info.Length > MaxBytes)
            {
                File.Move(path, Path.ChangeExtension(path, ".old.log"), overwrite: true);
            }

            File.AppendAllText(path, $"{timestamp:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}", FileEncoding);
        }
    }
}
