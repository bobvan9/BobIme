namespace BobIme.Shell.Interop;

/// <summary>
/// 听「前台窗口换人」和「窗口里焦点换控件」两件事。用系统事件而不是轮询：切窗口不多，但每次都得当场办完，
/// 晚了的话用户在游戏里敲下的第一个字母已经进了候选窗；同一个窗口里从按钮点到输入框不发前台事件，
/// 焦点事件才能把语义闸门重新问一次。
/// </summary>
internal sealed class FocusWatcher : IDisposable
{
    private readonly Native.WinEventProc _proc;
    private nint _handle;
    private nint _focusHandle;

    public FocusWatcher() => _proc = OnEvent;

    /// <summary>新的前台窗口句柄。回调这一路要快，别在这里读进程名以外的东西。</summary>
    public Action<nint>? OnForeground { get; init; }

    /// <summary>焦点控件变了，<c>hwnd</c> 是焦点所在的那扇窗（不一定是顶层窗，也不一定是前台窗）。</summary>
    public Action<nint>? OnFocus { get; init; }

    /// <summary>装不上不影响输入法本身，只是「按程序定档」的规则表不生效，所以返回而不抛。</summary>
    public bool Install()
    {
        _handle = Native.SetWinEventHook(
            Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
            0, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        // 焦点事件全系统都有，量比前台事件大得多；自家进程的（设置界面）用不上，挂 SKIPOWNPROCESS 少叫几次。
        _focusHandle = Native.SetWinEventHook(
            Native.EVENT_OBJECT_FOCUS, Native.EVENT_OBJECT_FOCUS,
            0, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
        return _handle != 0;
    }

    public void Dispose()
    {
        if (_handle != 0)
        {
            Native.UnhookWinEvent(_handle);
            _handle = 0;
        }

        if (_focusHandle != 0)
        {
            Native.UnhookWinEvent(_focusHandle);
            _focusHandle = 0;
        }
    }

    private void OnEvent(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // 异常冲出回调会把发送事件的进程带倒，这条一路什么都不该做。
        try
        {
            if (eventType == Native.EVENT_OBJECT_FOCUS)
            {
                OnFocus?.Invoke(hwnd);
            }
            else
            {
                OnForeground?.Invoke(hwnd);
            }
        }
        catch
        {
        }
    }
}
