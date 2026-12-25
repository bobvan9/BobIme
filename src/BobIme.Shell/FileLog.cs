using System.Globalization;
using System.Text;

namespace BobIme.Shell;

/// <summary>
/// 排查日志的小工具：一行一条追加到 <c>%APPDATA%\BobIme\</c> 下的文本文件。
/// 固定路径的 <see cref="Append"/> 给单测和旧路径用；主进程日志走 <see cref="AppendDated"/>：
/// 按天分文件（voice-2026-12-19.log），单日超过上限改名成同日期 .old.log，只保留最近 keepDays 天。
/// </summary>
internal static class FileLog
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly object Gate = new();

    public static void Append(string path, long maxBytes, string message, DateTime timestamp)
    {
        lock (Gate)
        {
            EnsureDirectory(path);
            AppendTo(path, maxBytes, message, timestamp);
        }
    }

    /// <summary>
    /// 按天分文件追加到 <c>{basePath 去掉扩展名}-yyyy-MM-dd{扩展名}</c>。当天文件超过 maxBytes 时
    /// 改名成同日期 .old.log（覆盖上一次的）；新建当天文件时顺手删掉早于最近 keepDays 天的日志（含 .old.log）。
    /// </summary>
    public static void AppendDated(string basePath, long maxBytes, int keepDays, string message, DateTime timestamp)
    {
        lock (Gate)
        {
            EnsureDirectory(basePath);
            var path = DatedPath(basePath, timestamp);
            var isNewFile = !File.Exists(path);
            AppendTo(path, maxBytes, message, timestamp);
            if (isNewFile)
            {
                DeleteOlderDays(basePath, timestamp.Date, keepDays);
            }
        }
    }

    /// <summary>
    /// 一次追加多行，每行带自己的时间戳（头几行是此刻，后面可以附最近事件的原始时间），只开一次文件。
    /// 分天、轮转、清理旧日志的口径和 <see cref="AppendDated"/> 一样，文件归属落到 <paramref name="now"/> 那一天。
    /// </summary>
    public static void AppendDatedLines(
        string basePath, long maxBytes, int keepDays, DateTime now,
        IReadOnlyList<(DateTime At, string Message)> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        lock (Gate)
        {
            EnsureDirectory(basePath);
            var path = DatedPath(basePath, now);
            var isNewFile = !File.Exists(path);
            AppendLinesTo(path, maxBytes, lines);
            if (isNewFile)
            {
                DeleteOlderDays(basePath, now.Date, keepDays);
            }
        }
    }

    /// <summary>当天日志路径：<c>voice.log</c> + 日期 → <c>voice-2026-12-19.log</c>。</summary>
    public static string DatedPath(string basePath, DateTime day)
    {
        var name = $"{Path.GetFileNameWithoutExtension(basePath)}-{day:yyyy-MM-dd}{Path.GetExtension(basePath)}";
        var directory = Path.GetDirectoryName(basePath);
        return string.IsNullOrEmpty(directory) ? name : Path.Combine(directory, name);
    }

    private static void EnsureDirectory(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private static void AppendTo(string path, long maxBytes, string message, DateTime timestamp) =>
        AppendLinesTo(path, maxBytes, [(timestamp, message)]);

    private static void AppendLinesTo(string path, long maxBytes, IReadOnlyList<(DateTime At, string Message)> lines)
    {
        var info = new FileInfo(path);
        if (info.Exists && info.Length > maxBytes)
        {
            File.Move(path, Path.ChangeExtension(path, ".old.log"), overwrite: true);
        }

        var text = new StringBuilder();
        foreach (var (at, message) in lines)
        {
            text.Append(at.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
                .Append(' ').Append(message).Append(Environment.NewLine);
        }

        File.AppendAllText(path, text.ToString(), FileEncoding);
    }

    private static void DeleteOlderDays(string basePath, DateTime today, int keepDays)
    {
        if (keepDays <= 0)
        {
            return;
        }

        var directory = Path.GetDirectoryName(basePath);
        if (string.IsNullOrEmpty(directory))
        {
            directory = ".";
        }

        var stem = Path.GetFileNameWithoutExtension(basePath);
        var extension = Path.GetExtension(basePath);
        var prefix = stem + "-";
        var cutoff = today.AddDays(-(keepDays - 1));
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, prefix + "*" + extension))
            {
                var name = Path.GetFileName(file);
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || !name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var middle = name[prefix.Length..^extension.Length];
                var isLogName = middle.Length == 10
                    || (middle.Length == 14 && middle.EndsWith(".old", StringComparison.OrdinalIgnoreCase));
                if (!isLogName
                    || !DateTime.TryParseExact(middle[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var date)
                    || date >= cutoff)
                {
                    continue;
                }

                TryDelete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理老日志失败不影响写日志本身。
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 被别的程序占着就等下次新建当天文件时再清。
        }
    }

    /// <summary>识别文本只留一小段进日志，长句别把一行撑爆。</summary>
    public static string Clip(string text, int max = 80)
    {
        text = text.ReplaceLineEndings(" ");
        return text.Length <= max ? text : text[..max] + "…";
    }
}
