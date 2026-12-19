using System.Drawing;
using System.Text;

namespace BobIme.Shell.Interop;

/// <summary>前台窗口是谁：程序名和它的完整路径。换窗口时决定用哪档输入要看它。</summary>
internal static class WindowInfo
{
    /// <summary>窗口的可执行文件名，例如 <c>Wow.exe</c>；读不到就是 <c>null</c>。</summary>
    public static string? ExeName(nint hwnd) => ProcessPath(hwnd) is { } path ? Path.GetFileName(path) : null;

    public static string? ProcessPath(nint hwnd)
    {
        if (hwnd == 0 || Native.GetWindowThreadProcessId(hwnd, out var pid) == 0)
        {
            return null;
        }

        var handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == 0)
        {
            // 权限不够（对方以管理员运行）或者进程已经退了。这种窗口本来也收不到我们的按键。
            return null;
        }

        try
        {
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            return Native.QueryFullProcessImageNameW(handle, 0, buffer, ref size)
                ? buffer.ToString(0, (int)size)
                : null;
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    /// <summary>焦点事件是不是我们自己这几个窗口发出来的。</summary>
    public static bool IsOwnProcess(nint hwnd) =>
        hwnd != 0 && Native.GetWindowThreadProcessId(hwnd, out var pid) != 0 && pid == (uint)Environment.ProcessId;

    /// <summary>前台窗口是不是任务栏、桌面这类 shell 窗口。</summary>
    public static bool IsShellWindow(nint hwnd) => ShellWindows.IsShell(ClassName(hwnd));

    /// <summary>带 WS_EX_NOACTIVATE 的窗口：点它、把它摆上来都不会真的被激活，用户没法拿它当打字对象。</summary>
    public static bool HasNoActivate(nint hwnd) =>
        hwnd != 0 && (Native.GetWindowLongPtrW(hwnd, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_NOACTIVATE) != 0;

    /// <summary>两条边都短于这个尺寸的窗口放不下光标和一行字，只是事件目标、辅助窗一类的东西。</summary>
    internal const int MinTypingSide = 32;

    /// <summary>
    /// 前台窗口没法当打字对象：看不见（最小化、被 DWM 藏起来、零尺寸或整个停在屏幕外，
    /// WPF 辅助窗常见的 2x2、坐标 -32000），小到放不下光标（RustDesk 的 Tao 线程事件目标
    /// 就是停在 (0,0) 的 16x16 可见窗），或者带 WS_EX_NOACTIVATE——用户点不到也激活不了，
    /// 成了前台只可能是被程序或系统推上去的。系统仍可能把这类窗口点成前台，
    /// 这时键发进去没人接，光标也无从谈起。
    /// </summary>
    public static bool IsUnseen(nint hwnd) => IsUnseen(hwnd, out _);

    /// <summary>
    /// 和 <see cref="IsUnseen(nint)"/> 同一次采样，顺带给出是哪条判据把它当成看不见的（排查日志跟在「看不见」后面）；
    /// 看得见时 <paramref name="why"/> 为空串。
    /// </summary>
    public static bool IsUnseen(nint hwnd, out string why)
    {
        if (hwnd == 0)
        {
            why = "句柄为空";
            return true;
        }

        var visible = Native.IsWindowVisible(hwnd);
        var iconic = Native.IsIconic(hwnd);
        var cloaked = Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out var value, sizeof(int)) == 0
            && value != 0;
        var bounds = Native.GetWindowRect(hwnd, out var rect)
            ? Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)
            : Rectangle.Empty;
        var exStyle = Native.GetWindowLongPtrW(hwnd, Native.GWL_EXSTYLE).ToInt64();
        var virtualScreen = new Rectangle(
            Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN),
            Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN),
            Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN),
            Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));
        why = UnseenWhy(visible, iconic, cloaked, bounds, virtualScreen, exStyle);
        return why.Length > 0;
    }

    /// <summary>判据单独摆出来，单测直接喂矩形和样式位，不用真去开窗口。</summary>
    internal static bool Unseen(
        bool visible, bool iconic, bool cloaked, Rectangle bounds, Rectangle screen, long exStyle) =>
        UnseenWhy(visible, iconic, cloaked, bounds, screen, exStyle).Length > 0;

    /// <summary>哪条判据把窗口当成看不见的（排查日志用）；看得见返回空串。</summary>
    internal static string UnseenWhy(
        bool visible, bool iconic, bool cloaked, Rectangle bounds, Rectangle screen, long exStyle) =>
        !visible ? "不可见"
        : iconic ? "最小化"
        : cloaked ? "被 DWM 隐藏"
        : bounds.Width <= 0 || bounds.Height <= 0 ? $"尺寸 {bounds.Width}x{bounds.Height}"
        : !bounds.IntersectsWith(screen) ? "在屏幕外"
        : bounds.Width < MinTypingSide && bounds.Height < MinTypingSide ? $"过小 {bounds.Width}x{bounds.Height}"
        : (exStyle & Native.WS_EX_NOACTIVATE) != 0 ? "NOACTIVATE"
        : "";

    /// <summary>窗口类名，例如 <c>Shell_TrayWnd</c>；读不到就是 <c>null</c>。</summary>
    public static string? ClassName(nint hwnd)
    {
        if (hwnd == 0)
        {
            return null;
        }

        var buffer = new StringBuilder(256);
        var length = Native.GetClassNameW(hwnd, buffer, buffer.Capacity);
        return length == 0 ? null : buffer.ToString(0, length);
    }

    /// <summary>排查日志里的一行窗口描述：句柄、进程名、窗口类、是否自家进程、是否 NOACTIVATE。</summary>
    public static string Describe(nint hwnd) =>
        FormatDescription(hwnd, ExeName(hwnd), ClassName(hwnd), IsOwnProcess(hwnd), HasNoActivate(hwnd));

    /// <summary>纯拼字符串，单测直接喂值。</summary>
    internal static string FormatDescription(
        nint hwnd, string? exeName, string? className, bool ownProcess, bool noActivate) =>
        $"hwnd=0x{(long)hwnd:X}，进程={exeName ?? "?"}，类={className ?? "?"}，"
        + $"自家={(ownProcess ? "是" : "否")}，NOACTIVATE={(noActivate ? "是" : "否")}";
}
