namespace BobIme.Shell;

/// <summary>
/// 输入闸门的排查日志：前台切换、闸门开关、焦点询问的判定和超时放行、单敲切档，按天写到
/// <c>%APPDATA%\BobIme\input-2026-12-19.log</c>（和 settings.json 同目录）。
/// 只记窗口描述、闸门状态、按键状态和判定结果，不记编码内容、上屏文字，绝不含任何 Key；
/// 单日超过 256 KB 时挪成同日期 .old.log，只保留最近 7 天；写不进去也不影响输入。
/// 内存里另留最近 <see cref="RecentCapacity"/> 条，连续单敲疑似卡住时和现场快照一起写出来。
/// </summary>
internal static class InputLog
{
    internal const long MaxBytes = 256 * 1024;
    internal const int KeepDays = 7;

    /// <summary>内存里保留最近多少条事件，快照时一起倒出来。</summary>
    internal const int RecentCapacity = 50;

    private static readonly object Gate = new();
    private static readonly RecentEvents Recent = new(RecentCapacity);

    private static string BasePath => CredentialFile.PathOf("input.log");

    public static string FilePathFor(DateTime day) => FileLog.DatedPath(BasePath, day);

    public static void Write(string message)
    {
        var at = DateTime.Now;
        lock (Gate)
        {
            Recent.Add(at, message);
        }

        Append(at, message);
    }

    /// <summary>最近事件的内存副本（旧→新，带原时间戳），采集卡住快照用。</summary>
    public static IReadOnlyList<(DateTime At, string Message)> RecentSnapshot()
    {
        lock (Gate)
        {
            return Recent.Snapshot();
        }
    }

    /// <summary>
    /// 写一块「卡住诊断」现场快照：头行进最近事件缓冲（下一份快照能看到），明细缩进跟在后面，
    /// 最近事件按原时间戳附在最后。只开一次文件，不把明细和附录再塞回环形缓冲——
    /// 否则快照自己就把之前的事件挤出缓冲了。
    /// </summary>
    public static void WriteSnapshot(
        DateTime at, string header, IReadOnlyList<string> detail,
        IReadOnlyList<(DateTime At, string Message)> recent)
    {
        lock (Gate)
        {
            Recent.Add(at, header);
        }

        var lines = new List<(DateTime At, string Message)>(1 + detail.Count + recent.Count + 1)
        {
            (at, header),
        };
        foreach (var line in detail)
        {
            lines.Add((at, "  " + line));
        }

        if (recent.Count > 0)
        {
            lines.Add((at, $"  最近事件（旧→新，{recent.Count} 条）："));
            foreach (var item in recent)
            {
                lines.Add((item.At, "    " + item.Message));
            }
        }

        try
        {
            FileLog.AppendDatedLines(BasePath, MaxBytes, KeepDays, at, lines);
        }
        catch (Exception)
        {
            // 日志只是排查用，写不进去不能让输入跟着坏。
        }
    }

    private static void Append(DateTime at, string message)
    {
        try
        {
            FileLog.AppendDated(BasePath, MaxBytes, KeepDays, message, at);
        }
        catch (Exception)
        {
            // 日志只是排查用，写不进去不能让输入跟着坏。
        }
    }
}
