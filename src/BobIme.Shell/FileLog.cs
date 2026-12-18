using System.Text;

namespace BobIme.Shell;

/// <summary>
/// 排查日志的小工具：一行一条追加到 <c>%APPDATA%\BobIme\</c> 下的文本文件，超过上限就把旧文件改名成 .old.log。
/// 主进程里语音、翻译各用各的文件、各用各的上限。
/// </summary>
internal static class FileLog
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly object Gate = new();

    public static void Append(string path, long maxBytes, string message, DateTime timestamp)
    {
        lock (Gate)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var info = new FileInfo(path);
            if (info.Exists && info.Length > maxBytes)
            {
                File.Move(path, Path.ChangeExtension(path, ".old.log"), overwrite: true);
            }

            File.AppendAllText(path, $"{timestamp:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}", FileEncoding);
        }
    }

    /// <summary>识别文本只留一小段进日志，长句别把一行撑爆。</summary>
    public static string Clip(string text, int max = 80)
    {
        text = text.ReplaceLineEndings(" ");
        return text.Length <= max ? text : text[..max] + "…";
    }
}
