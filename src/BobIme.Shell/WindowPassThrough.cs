namespace BobIme.Shell;

/// <summary>
/// 「整窗放行」名单里的一项：这个程序在前台时 Bob 五笔整个撒手，一个键都不碰。
/// 程序名只认文件名，写成 <c>rustdesk</c>、<c>RustDesk.exe</c> 或者整条路径都算同一个，大小写无所谓。
/// 和「按程序定档」分开存：定档只自动切中英文档位，输入法照常处理按键；放行是完全不处理按键，两回事。
/// </summary>
public static class WindowPassThrough
{
    /// <summary>再多也没法一一核对，给设置界面留个上限。</summary>
    public const int Max = 32;

    /// <summary>这个程序在放行名单里没有；不在名单里返回 false。</summary>
    public static bool Matches(IReadOnlyList<string>? windows, string? exeName)
    {
        var want = WindowRule.Key(exeName);
        return want.Length > 0
            && windows is not null
            && windows.Any(window => WindowRule.Key(window) == want);
    }

    /// <summary>空项丢掉，同一个程序的重复项只留先出现的那条，超出上限截断。</summary>
    public static List<string> Normalize(IEnumerable<string?>? windows)
    {
        var seen = new HashSet<string>();
        var kept = new List<string>();
        foreach (var window in windows ?? [])
        {
            var name = (window ?? "").Trim();
            var key = WindowRule.Key(name);
            if (key.Length == 0 || !seen.Add(key) || kept.Count >= Max)
            {
                continue;
            }

            kept.Add(name);
        }

        return kept;
    }

    /// <summary>
    /// 同一个程序登记了不止一次时，返回撞车的程序名（按名单里的先后，第一条不算）。
    /// 设置界面拦下保存，别悄悄丢掉后一条。
    /// </summary>
    public static List<string> Duplicates(IEnumerable<string>? windows)
    {
        var seen = new HashSet<string>();
        var clash = new List<string>();
        foreach (var window in windows ?? [])
        {
            var key = WindowRule.Key(window);
            if (key.Length > 0 && !seen.Add(key))
            {
                clash.Add(window.Trim());
            }
        }

        return clash;
    }

    /// <summary>同一个程序同时出现在定档规则表和放行名单里时，返回撞车的程序名。</summary>
    public static List<string> Overlap(IEnumerable<WindowRule>? rules, IEnumerable<string>? windows)
    {
        var passKeys = new HashSet<string>(
            (windows ?? []).Select(WindowRule.Key).Where(key => key.Length > 0));
        var seen = new HashSet<string>();
        var clash = new List<string>();
        foreach (var rule in rules ?? [])
        {
            var key = WindowRule.Key(rule.Name);
            if (key.Length > 0 && passKeys.Contains(key) && seen.Add(key))
            {
                clash.Add(rule.Name.Trim());
            }
        }

        return clash;
    }
}
