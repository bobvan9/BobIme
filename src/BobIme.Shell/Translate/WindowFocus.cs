using BobIme.Shell.Interop;

namespace BobIme.Shell.Translate;

/// <summary>
/// 把自家小窗（截图框选层、翻译窗口）抢到前台：进程在后台时 Windows 不让随便 SetForegroundWindow，
/// 临时挂到当前前台窗口的线程输入上再设就能设过去。不这么做，窗口虽然弹出来了，键盘焦点还在原来的程序里。
/// </summary>
internal static class WindowFocus
{
    public static void Force(Form form)
    {
        var hwnd = form.Handle;
        var foreground = Native.GetForegroundWindow();
        var targetThread = foreground == 0 ? 0 : Native.GetWindowThreadProcessId(foreground, out _);
        var current = Native.GetCurrentThreadId();
        var attached = targetThread != 0 && targetThread != current && Native.AttachThreadInput(current, targetThread, true);
        try
        {
            Native.BringWindowToTop(hwnd);
            Native.SetForegroundWindow(hwnd);
            form.Activate();
        }
        finally
        {
            if (attached)
            {
                Native.AttachThreadInput(current, targetThread, false);
            }
        }
    }
}
