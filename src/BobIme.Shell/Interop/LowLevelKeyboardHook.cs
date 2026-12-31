using System.Runtime.InteropServices;

namespace BobIme.Shell.Interop;

public readonly record struct KeyEvent(
    uint Vk, uint Scan, bool Ctrl, bool Alt, bool Shift, bool CapsLock);

/// <summary>
/// 全局低级键盘钩子。回调必须极快返回，所以只做按键翻译，不做上屏。
/// </summary>
internal sealed class LowLevelKeyboardHook : IDisposable
{
    private readonly Native.HookProc _proc;
    private readonly Native.HookProc _mouseProc;

    /// <summary>
    /// 按住不放的自动连发两次 keydown 最多隔 1 秒左右（首次延迟上限 1 秒、之后间隔上限 0.4 秒）。
    /// 已吞键隔了 1.5 秒以上才又来的 keydown 只能是上一次的抬起没传到钩子（回调超时被系统跳过、锁屏/UAC 换桌面等），
    /// 当成新的一下放回正常判定，否则这个键会被「还按着」的记号一直吞到下一次抬起传到为止。
    /// </summary>
    internal const long RepeatGapMs = 1500;

    /// <summary>测试用：可替换的毫秒时钟。</summary>
    internal Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    private readonly HashSet<uint> _downModifiers = [];
    private readonly HashSet<uint> _swallowed = [];
    private readonly Dictionary<uint, long> _swallowedAt = [];
    private nint _handle;
    private nint _mouseHandle;
    private bool _reentrant;
    private uint _tapKey;
    private bool _tapArmed;
    private AltDeferState _altState;
    private uint _deferredAltVk;
    private uint _deferredAltScan;
    private long _lastEventTick;
    private long _lastTapKeyTick;
    private bool _lastTapKeyUp;
    private long _eventCount;

    private enum AltDeferState
    {
        None,
        Pending,
        Claimed,
        Replayed,
    }

    public LowLevelKeyboardHook()
    {
        _proc = Proc;
        _mouseProc = MouseProc;
    }

    /// <summary>返回 true 表示该键被吞下，不再传给目标程序。</summary>
    public required Func<KeyEvent, bool> OnKeyDown { get; init; }

    /// <summary>
    /// 当前有没有生效中的「Alt 不带 Ctrl」快捷键。有的话物理 Alt 按下先扣在钩子里：
    /// 下一个非修饰键若是我们的组合键就一路扣到 Alt 抬起，目标程序完全收不到 Alt；
    /// 不是我们的键，就在放行那个键之前用 SendInput 把 Alt 补下去，目标程序照常走菜单、Alt+Tab、Alt+F4。
    /// </summary>
    public Func<bool>? DeferAlt { get; set; }

    /// <summary>
    /// 有没有带 Shift 的 Alt 组合快捷键。没有的话，扣着 Alt 时一看到 Shift 就先把 Alt 补下去，
    /// 让 Alt+Shift 切输入语言这类修饰键组合照常送到系统；有的话要等主键判完。
    /// </summary>
    public Func<bool>? DeferAltWithShift { get; set; }

    /// <summary>测试用：把补发的 Alt 事件引到记录器上，不真的发给系统。</summary>
    internal Action<uint, uint, bool>? ReplayKey { get; set; }

    /// <summary>单敲判定要等抬起，所以单独给一条回调，用来切中/英。</summary>
    public Action? OnTap { get; init; }

    /// <summary>
    /// 全局鼠标按键按下回调（左/右/中/X1/X2），参数是屏幕坐标。
    /// 回调跑在钩子线程，只做轻量判断，要动窗口就自己投递回消息循环。
    /// </summary>
    public Action<int, int>? OnMouseDown { get; init; }

    /// <summary>
    /// 抬起回调，给语音的「按住说话」判松手。吞过 keydown 的键也照样回调（放在吞 keyup 的早退之前），
    /// 否则一个被我们吃掉的触发键抬起时，按住说话就等不到结束信号了。
    /// </summary>
    public Action<KeyEvent>? OnKeyUp { get; init; }

    /// <summary>要监听单敲的修饰键 VK；置 0 就不监听。设置界面里改。</summary>
    public uint TapKey
    {
        get => _tapKey;
        set
        {
            _tapKey = value;
            _tapArmed = false;
            _lastTapKeyTick = 0;
            _lastTapKeyUp = false;
        }
    }

    /// <summary>排查用：最近一次（非本程序注入的）按键事件时刻，0 表示钩子还没收到过。</summary>
    internal long LastEventTick => _lastEventTick;

    /// <summary>排查用：最近一次收到切档键（按下或抬起）的时刻，0 表示还没收到过；换了绑定会归零。</summary>
    internal long LastTapKeyTick => _lastTapKeyTick;

    /// <summary>排查用：最近一次收到的切档键事件是不是抬起（只收到按下就说明抬起丢了）。</summary>
    internal bool LastTapKeyWasUp => _lastTapKeyUp;

    internal bool IsKeyboardInstalled => _handle != 0;

    internal bool IsMouseInstalled => _mouseHandle != 0;

    /// <summary>测试用：替换查物理键态的方法，默认问 GetAsyncKeyState。</summary>
    internal Func<uint, bool> PhysicalDown { get; set; } = InputDiagnostics.IsPhysicallyDown;

    /// <summary>
    /// 按键录入框那个窗口的句柄。前台窗口是它时一律放行，
    /// 否则录入框要接的组合键会先被钩子吞掉；置 0 就没有这个闸门。
    /// </summary>
    public nint CaptureOwner { get; set; }

    public void Install()
    {
        _handle = Native.SetWindowsHookExW(
            Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandleW(null), 0);
        if (_handle == 0)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "安装键盘钩子失败");
        }

        _mouseHandle = Native.SetWindowsHookExW(
            Native.WH_MOUSE_LL, _mouseProc, Native.GetModuleHandleW(null), 0);
        if (_mouseHandle == 0)
        {
            var error = Marshal.GetLastWin32Error();
            Native.UnhookWindowsHookEx(_handle);
            _handle = 0;
            throw new System.ComponentModel.Win32Exception(error, "安装鼠标钩子失败");
        }
    }

    public void Dispose()
    {
        if (_mouseHandle != 0)
        {
            Native.UnhookWindowsHookEx(_mouseHandle);
            _mouseHandle = 0;
        }

        if (_handle != 0)
        {
            Native.UnhookWindowsHookEx(_handle);
            _handle = 0;
        }
    }

    internal nint Proc(int nCode, nint wParam, nint lParam)
    {
        if (nCode < 0)
        {
            return Native.CallNextHookEx(_handle, nCode, wParam, lParam);
        }

        var raw = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
        var message = (int)wParam;
        var isDown = message is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN;
        var isUp = message is Native.WM_KEYUP or Native.WM_SYSKEYUP;
        var now = Clock();

        // 自己上屏的 SendInput 事件带 SelfInjectedTag，照常送给目标程序，否则送出的字会被这道闸门吃回去。
        // 只认标记、不认 LLKHF_INJECTED：远程控制软件（RustDesk 等）转发的按键全带注入位，
        // 见注入位就跳的话远程时整个输入法都是哑的。
        if (raw.dwExtraInfo == Native.SelfInjectedTag)
        {
            return Native.CallNextHookEx(_handle, nCode, wParam, lParam);
        }

        // 活性记号要在「放行窗口」分支之前记：放行期间钩子照样收到按键，一样能证明钩子活着。
        _lastEventTick = now;
        _eventCount++;
        if (_tapKey != 0 && raw.vkCode == _tapKey)
        {
            _lastTapKeyTick = now;
            _lastTapKeyUp = isUp;
        }

        // 修饰键按住状态在放行期间也照记：比如按快捷键弹出设置窗口时前台已经是我们的窗口，
        // 松开 Ctrl、Alt 不记的话账本里会一直留着「还按着」，回到普通窗口后输入法以为 Ctrl 还按着，
        // 打字全被当成组合键放过去。
        // 也照记左右 Alt：Ctrl 按着时系统给 Alt 的 raw.flags 不带 LLKHF_ALTDOWN，只看标志位会漏判 Ctrl+Alt 组合。
        if (isDown && IsModifier(raw.vkCode))
        {
            _downModifiers.Add(raw.vkCode);
        }
        else if (isUp)
        {
            _downModifiers.Remove(raw.vkCode);
        }

        var key = new KeyEvent(
            raw.vkCode, raw.scanCode, CtrlDown, AltDown || (raw.flags & Native.LLKHF_ALTDOWN) != 0,
            ShiftDown, CapsLockOn);

        // 放行窗口（按键录入框等）在前台时按键全归窗口自己，不进输入法；
        // 但 keyup 还是要通知语音一声：触发键在放行窗口里松开也得清掉「还按着」的记号，不然下次按要先空按一下。
        if (Capturing())
        {
            if (isUp)
            {
                OnKeyUp?.Invoke(key);
                if (IsAlt(raw.vkCode) && HandleAltKeyUp(raw.vkCode, deliverBare: false))
                {
                    return 1;
                }

                if (Unswallow(raw.vkCode))
                {
                    return 1;
                }
            }
            else if (isDown)
            {
                if (IsAlt(raw.vkCode) && _altState is AltDeferState.Pending or AltDeferState.Claimed)
                {
                    return 1;
                }

                if (_swallowed.Contains(raw.vkCode))
                {
                    _swallowedAt[raw.vkCode] = now;
                    return 1;
                }
            }

            return Native.CallNextHookEx(_handle, nCode, wParam, lParam);
        }

        TrackTap(raw.vkCode, isDown, isUp);

        if (isUp)
        {
            OnKeyUp?.Invoke(key);
            if (IsAlt(raw.vkCode) && HandleAltKeyUp(raw.vkCode, deliverBare: true))
            {
                return 1;
            }

            // 吞过 keydown 的键要把 keyup 一起吞掉，免得目标程序收到孤立的抬起。
            if (Unswallow(raw.vkCode))
            {
                return 1;
            }
        }

        if (isDown && !_reentrant)
        {
            if (IsAlt(raw.vkCode) && _altState is AltDeferState.Pending or AltDeferState.Claimed)
            {
                // 主 Alt 已经扣着，另一边的 Alt 也一起扣；等主 Alt 抬起再按状态收尾。
                Swallow(raw.vkCode, now);
                return 1;
            }

            // 被吞键的自动连发继续吞：不然按住快捷键时松开修饰键或组合键本身，连发会漏给目标程序。
            // 隔了远超连发间隔的按下不是连发，是上一次抬起没传到钩子之后的新按下，撤掉吞键记号重新判定。
            if (_swallowed.Contains(raw.vkCode))
            {
                if (now - _swallowedAt[raw.vkCode] < RepeatGapMs)
                {
                    _swallowedAt[raw.vkCode] = now;
                    return 1;
                }

                Unswallow(raw.vkCode);
            }

            _reentrant = true;
            bool swallow;
            try
            {
                swallow = OnKeyDown(key);
            }
            finally
            {
                _reentrant = false;
            }

            if (swallow)
            {
                Swallow(raw.vkCode, now);
                if (_altState == AltDeferState.Pending && !IsModifier(raw.vkCode))
                {
                    _altState = AltDeferState.Claimed;
                }

                return 1;
            }

            if (_altState == AltDeferState.Pending && IsShift(raw.vkCode)
                && DeferAltWithShift?.Invoke() != true)
            {
                // 没有带 Shift 的 Alt 快捷键：先把 Alt 补下去，再放行 Shift，Alt+Shift 才是一个完整的组合。
                ReleaseDeferredAlt();
            }

            if (_altState is AltDeferState.Pending or AltDeferState.Claimed
                && !IsModifier(raw.vkCode))
            {
                // 不是我们的快捷键：把先前扣下的 Alt 在当前键放行前补回给目标程序。
                ReleaseDeferredAlt();
            }

            if (IsAlt(raw.vkCode) && _altState == AltDeferState.None
                && !CtrlDown && DeferAlt?.Invoke() == true)
            {
                _deferredAltVk = raw.vkCode;
                _deferredAltScan = raw.scanCode;
                _altState = AltDeferState.Pending;
                Swallow(raw.vkCode, now);
                return 1;
            }
        }

        return Native.CallNextHookEx(_handle, nCode, wParam, lParam);
    }

    internal nint MouseProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var message = (int)wParam;
            if (_altState is AltDeferState.Pending or AltDeferState.Claimed
                && IsMouseReplayTrigger(message)
                && !Capturing())
            {
                // Alt 还扣着时点了鼠标：Alt+点击/滚轮要照常生效，先把 Alt 补到鼠标事件前面。
                ReleaseDeferredAlt();
            }

            if (IsMouseButtonDown(message) && OnMouseDown is { } onMouseDown && lParam != 0)
            {
                try
                {
                    var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                    onMouseDown(info.pt.X, info.pt.Y);
                }
                catch
                {
                    // 钩子回调不能把异常抛给系统；一次解析失败不该拦住后面的鼠标事件。
                }
            }
        }

        return Native.CallNextHookEx(_mouseHandle, nCode, wParam, lParam);
    }

    private static bool IsMouseButtonDown(int message) =>
        message is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN
            or Native.WM_MBUTTONDOWN or Native.WM_XBUTTONDOWN;

    private static bool IsMouseReplayTrigger(int message) =>
        IsMouseButtonDown(message) || message is Native.WM_MOUSEWHEEL or Native.WM_MOUSEHWHEEL;

    private bool HandleAltKeyUp(uint vk, bool deliverBare)
    {
        switch (_altState)
        {
            case AltDeferState.Pending when vk == _deferredAltVk:
            {
                var altVk = _deferredAltVk;
                var altScan = _deferredAltScan;
                ClearDeferredAlt();
                Unswallow(vk);
                if (deliverBare)
                {
                    SendBareAlt(altVk, altScan);
                }

                return true;
            }
            case AltDeferState.Pending:
                return Unswallow(vk);
            case AltDeferState.Claimed when vk == _deferredAltVk:
                ClearDeferredAlt();
                Unswallow(vk);
                return true;
            case AltDeferState.Claimed:
                return Unswallow(vk);
            case AltDeferState.Replayed when vk == _deferredAltVk:
                ClearDeferredAlt();
                return false;
            default:
                return false;
        }
    }

    private void ReleaseDeferredAlt()
    {
        var altVk = _deferredAltVk;
        var altScan = _deferredAltScan;
        _altState = AltDeferState.Replayed;
        Unswallow(altVk);
        SendAlt(altVk, altScan, down: true);
    }

    private void Swallow(uint vk, long now)
    {
        _swallowed.Add(vk);
        _swallowedAt[vk] = now;
    }

    private bool Unswallow(uint vk)
    {
        _swallowedAt.Remove(vk);
        return _swallowed.Remove(vk);
    }

    private void ClearDeferredAlt()
    {
        _altState = AltDeferState.None;
        _deferredAltVk = 0;
        _deferredAltScan = 0;
    }

    private void SendAlt(uint vk, uint scan, bool down)
    {
        if (ReplayKey is { } replay)
        {
            replay(vk, scan, down);
            return;
        }

        Native.INPUT[] inputs = [AltInput(vk, scan, down)];
        Native.SendInput(1, inputs, Native.INPUT.Size);
    }

    private void SendBareAlt(uint vk, uint scan)
    {
        if (ReplayKey is { } replay)
        {
            replay(vk, scan, true);
            replay(vk, scan, false);
            return;
        }

        Native.INPUT[] inputs = [AltInput(vk, scan, down: true), AltInput(vk, scan, down: false)];
        Native.SendInput((uint)inputs.Length, inputs, Native.INPUT.Size);
    }

    private static Native.INPUT AltInput(uint vk, uint scan, bool down) => new()
    {
        type = 1,
        U = new Native.INPUTUNION
        {
            ki = new Native.KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = (ushort)scan,
                dwFlags = down ? 0u : Native.KEYEVENTF_KEYUP,
                dwExtraInfo = Native.SelfInjectedTag,
            },
        },
    };

    // 判定「单敲」要等抬起：按住那个修饰键期间碰过任何一个别的键，就不算单敲。
    // 这段跑在钩子回调里，只能记账和投递，不许干活。
    private void TrackTap(uint vk, bool isDown, bool isUp)
    {
        if (_tapKey == 0)
        {
            return;
        }

        if (isDown)
        {
            _tapArmed = vk == _tapKey;
            return;
        }

        if (!isUp || vk != _tapKey || !_tapArmed)
        {
            return;
        }

        _tapArmed = false;
        OnTap?.Invoke();
    }

    /// <summary>
    /// 排查用：把钩子内部状态摊成几行日志。<paramref name="now"/> 是当前毫秒时钟（和 <see cref="Clock"/> 同一口径）。
    /// 只列修饰键账本、被吞键、Alt 延迟状态和钩子活性，不涉及任何编码或上屏内容。
    /// </summary>
    internal IReadOnlyList<string> DescribeState(long now)
    {
        var keyboard = IsKeyboardInstalled ? "已装" : "没装";
        var mouse = IsMouseInstalled ? "已装" : "没装";
        var tapKey = TapKey == 0 ? "未监听" : InputDiagnostics.DescribeKey(TapKey);
        var capture = CaptureOwner == 0 ? "未设" : Capturing() ? "正在放行" : "未命中";
        var eventAge = LastEventTick == 0 ? "还没收到过" : $"{Math.Max(0, now - LastEventTick)} ms 前";
        var tapAge = LastTapKeyTick == 0
            ? "还没收到过"
            : $"{Math.Max(0, now - LastTapKeyTick)} ms 前（{(LastTapKeyWasUp ? "抬起" : "按下")}）";
        return
        [
            $"钩子：键盘={keyboard}，鼠标={mouse}，切档键={tapKey}，单敲已备好={InputDiagnostics.YesNo(_tapArmed)}，"
                + $"重入={InputDiagnostics.YesNo(_reentrant)}，放行窗口={capture}",
            $"钩子修饰键账本：{InputDiagnostics.DescribeModifierLedger(_downModifiers, PhysicalDown)}",
            $"被吞键：{DescribeSwallowed(now)}",
            $"Alt 延迟：{DescribeAltState()}",
            $"钩子活性：最近按键事件 {eventAge}（累计 {_eventCount} 条）；最近收到切档键 {tapAge}",
        ];
    }

    private string DescribeSwallowed(long now)
    {
        if (_swallowed.Count == 0)
        {
            return "无";
        }

        var parts = _swallowed
            .OrderBy(vk => vk)
            .Select(vk =>
            {
                var age = _swallowedAt.TryGetValue(vk, out var at) ? Math.Max(0, now - at) : 0;
                return $"{InputDiagnostics.DescribeKey(vk)}（已吞 {age} ms）";
            });
        return string.Join("、", parts);
    }

    private string DescribeAltState() => _altState == AltDeferState.None
        ? "无"
        : $"{_altState}（{InputDiagnostics.DescribeKey(_deferredAltVk)}）";

    /// <summary>只看前台窗口：Alt+Tab 切到别的程序之后，钩子照常工作。</summary>
    private bool Capturing()
    {
        var foreground = Native.GetForegroundWindow();
        return CaptureOwner != 0 && foreground == CaptureOwner;
    }

    // 钩子回调里每按一下都要问这三个，所以写成直接查集合：Any(_downModifiers.Contains) 每问一次
    // 都要现造一个委托加一个枚举器，按键一密集就是白白往上堆垃圾。
    private bool CtrlDown =>
        _downModifiers.Contains(Native.VK_CONTROL) || _downModifiers.Contains(0xA2) || _downModifiers.Contains(0xA3);

    private bool AltDown =>
        _downModifiers.Contains(Native.VK_MENU) || _downModifiers.Contains(0xA4) || _downModifiers.Contains(0xA5);

    private bool ShiftDown =>
        _downModifiers.Contains(Native.VK_SHIFT) || _downModifiers.Contains(0xA0) || _downModifiers.Contains(0xA1);

    // 最低位是 Caps Lock 的切换状态，现读现用。
    private static bool CapsLockOn => (Native.GetKeyState((int)Native.VK_CAPITAL) & 1) != 0;

    private static bool IsAlt(uint vk) => vk is Native.VK_MENU or 0xA4 or 0xA5;

    private static bool IsShift(uint vk) => vk is Native.VK_SHIFT or 0xA0 or 0xA1;

    private static bool IsModifier(uint vk) =>
        vk is Native.VK_SHIFT or Native.VK_CONTROL or Native.VK_MENU or Native.VK_LWIN or Native.VK_RWIN
            or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;
}
