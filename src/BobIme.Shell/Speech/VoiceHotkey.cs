using BobIme.Shell.Interop;

namespace BobIme.Shell.Speech;

public enum VoiceHotkeyAction
{
    None,
    Start,
    Stop,
    Cancel,
}

/// <summary><see cref="Consume"/> 为真表示这个 keydown 被语音吞掉，不再传给目标程序。</summary>
public readonly record struct VoiceHotkeyResult(bool Consume, VoiceHotkeyAction Action);

/// <summary>
/// 语音触发键的状态机：钩子回调线程里喂 keydown/keyup，吐出开始、结束、取消三种动作。
/// 只管按键编排，不碰麦克风和界面，方便单测。
/// <para>
/// 三种触发键形态各有各的讲究：单敲修饰键（默认左 Ctrl）按住说话时修饰键本身放行，
/// 期间敲别的键照常组成 Ctrl+C 之类的组合键并取消这次说话；Alt 左右键会弹出菜单栏所以吞掉。
/// 裸键和带修饰键的组合键按住说话时吞掉 keydown，连发也吞；按一下开始档每按一次切换，
/// 靠 keyup 记住「这一下按过了」，连发不算再按一下。
/// </para>
/// </summary>
public sealed class VoiceHotkey
{
    private const uint VkEscape = 0x1B;

    private readonly object _gate = new();
    private KeyBinding _trigger;
    private VoiceTriggerMode _mode = VoiceTriggerMode.Hold;
    private State _state = State.Idle;
    private bool _armed;
    private uint _triggerVk;
    private uint _ignoreUntilUp;
    private uint _repeatVk;
    private bool _swallowTap;

    private enum State
    {
        Idle,
        Holding,
        Active,
    }

    public KeyBinding Trigger
    {
        get
        {
            lock (_gate)
            {
                return _trigger;
            }
        }
        set
        {
            lock (_gate)
            {
                _trigger = value;
                ResetLocked();
            }
        }
    }

    public VoiceTriggerMode Mode
    {
        get
        {
            lock (_gate)
            {
                return _mode;
            }
        }
        set
        {
            lock (_gate)
            {
                _mode = value;
                ResetLocked();
            }
        }
    }

    public bool IsRecording
    {
        get
        {
            lock (_gate)
            {
                return _state != State.Idle;
            }
        }
    }

    /// <summary>设置改了：状态整个清零，连「等键抬起」的记号也不留。</summary>
    public void Reset()
    {
        lock (_gate)
        {
            ResetLocked();
        }
    }

    /// <summary>外部让这次说话作废（切前台、打开设置、停用输入法）：复位，但记住触发键还按着，连发别再开一段。</summary>
    public void Abort()
    {
        lock (_gate)
        {
            // 按一下开始档里刚按下触发键、还没抬起就被打断时，那半下不算数，抬起别当成按了一下。
            _armed = false;
            if (_state == State.Idle)
            {
                return;
            }

            _ignoreUntilUp = _triggerVk;
            _state = State.Idle;
            _triggerVk = 0;
        }
    }

    public VoiceHotkeyResult OnKeyDown(KeyEvent key)
    {
        lock (_gate)
        {
            var trigger = _trigger;
            if (trigger.IsNone)
            {
                return default;
            }

            // 取消之后触发键还按着：自动连发的 keydown 吃掉（裸键/组合键原本就吞）或放行（修饰键），直到它抬起。
            // 单敲 Alt 这类按下被吞掉的修饰键，连发也得跟着吞：只把连发放出去、抬起又被钩子吞掉，
            // 目标程序就只见按下不见抬起，Alt 会一直「卡着」（浏览器里点链接变成 Alt+点击下载）。
            if (_ignoreUntilUp != 0 && key.Vk == _ignoreUntilUp)
            {
                return new VoiceHotkeyResult(!trigger.IsTap || _swallowTap, VoiceHotkeyAction.None);
            }

            // 录音途中按 Esc 是取消；触发键自己就是 Esc 时让给下面的正常逻辑。
            if (_state != State.Idle && key.Vk == VkEscape && trigger.Vk != VkEscape)
            {
                return CancelLocked(consume: true);
            }

            if (trigger.IsTap)
            {
                return OnTapKeyDownLocked(key, trigger);
            }

            return OnKeyDownLocked(key, trigger);
        }
    }

    public VoiceHotkeyResult OnKeyUp(KeyEvent key)
    {
        lock (_gate)
        {
            if (_ignoreUntilUp != 0 && key.Vk == _ignoreUntilUp)
            {
                _ignoreUntilUp = 0;
                _swallowTap = false;
                return default;
            }

            if (_repeatVk == key.Vk)
            {
                _repeatVk = 0;
            }

            var trigger = _trigger;
            if (trigger.IsNone)
            {
                return default;
            }

            if (trigger.IsTap)
            {
                return OnTapKeyUpLocked(key, trigger);
            }

            if (_state == State.Holding && key.Vk == _triggerVk)
            {
                _state = State.Idle;
                _triggerVk = 0;
                return new VoiceHotkeyResult(false, VoiceHotkeyAction.Stop);
            }

            return default;
        }
    }

    private VoiceHotkeyResult OnTapKeyDownLocked(KeyEvent key, KeyBinding trigger)
    {
        if (key.Vk == trigger.Vk)
        {
            // 按住说话的自动连发不算新的一下；按下被吞掉的（Alt）连发也得跟着吞，理由同 OnKeyDown 里的忽略分支。
            if (_state == State.Holding)
            {
                return new VoiceHotkeyResult(_swallowTap, VoiceHotkeyAction.None);
            }

            if (_mode == VoiceTriggerMode.Hold)
            {
                _state = State.Holding;
                _triggerVk = key.Vk;
                _armed = false;
                // Ctrl、Shift 单按不碍事，放行；Alt 会去激活菜单栏，得吞。
                _swallowTap = !IsHarmlessModifier(key.Vk);
                return new VoiceHotkeyResult(_swallowTap, VoiceHotkeyAction.Start);
            }

            // 按一下开始档：等抬起才算轻点，按住再碰别的键就是组合键。
            _armed = true;
            _swallowTap = false;
            return default;
        }

        // 按了别的键：单敲作废；正在按住说话的话，这次说话也算被组合键打断。
        _armed = false;
        if (_state == State.Holding)
        {
            _ignoreUntilUp = _triggerVk;
            _state = State.Idle;
            _triggerVk = 0;
            return new VoiceHotkeyResult(false, VoiceHotkeyAction.Cancel);
        }

        return default;
    }

    private VoiceHotkeyResult OnTapKeyUpLocked(KeyEvent key, KeyBinding trigger)
    {
        if (key.Vk != trigger.Vk)
        {
            return default;
        }

        if (_state == State.Holding && _triggerVk == key.Vk)
        {
            _state = State.Idle;
            _triggerVk = 0;
            _swallowTap = false;
            return new VoiceHotkeyResult(false, VoiceHotkeyAction.Stop);
        }

        var armed = _armed;
        _armed = false;
        if (_mode != VoiceTriggerMode.Toggle || !armed)
        {
            return default;
        }

        if (_state == State.Active)
        {
            _state = State.Idle;
            return new VoiceHotkeyResult(false, VoiceHotkeyAction.Stop);
        }

        _state = State.Active;
        return new VoiceHotkeyResult(false, VoiceHotkeyAction.Start);
    }

    private VoiceHotkeyResult OnKeyDownLocked(KeyEvent key, KeyBinding trigger)
    {
        // 按住说话期间触发键的连发吞掉；敲了别的键就说明不是一直按着，取消这次说话并放行那个键。
        if (_state == State.Holding)
        {
            if (key.Vk == _triggerVk)
            {
                return new VoiceHotkeyResult(true, VoiceHotkeyAction.None);
            }

            _ignoreUntilUp = _triggerVk;
            _state = State.Idle;
            _triggerVk = 0;
            return new VoiceHotkeyResult(false, VoiceHotkeyAction.Cancel);
        }

        if (!trigger.Matches(key.Vk, key.Ctrl, key.Alt, key.Shift))
        {
            return default;
        }

        if (_mode == VoiceTriggerMode.Hold)
        {
            _state = State.Holding;
            _triggerVk = key.Vk;
            return new VoiceHotkeyResult(true, VoiceHotkeyAction.Start);
        }

        // 按一下开始/再按一下结束：按住不放的连发不能当成再按一下，靠 _repeatVk 认出来。
        if (_repeatVk == key.Vk)
        {
            return new VoiceHotkeyResult(true, VoiceHotkeyAction.None);
        }

        _repeatVk = key.Vk;
        if (_state == State.Active)
        {
            _state = State.Idle;
            return new VoiceHotkeyResult(true, VoiceHotkeyAction.Stop);
        }

        _state = State.Active;
        return new VoiceHotkeyResult(true, VoiceHotkeyAction.Start);
    }

    private VoiceHotkeyResult CancelLocked(bool consume)
    {
        _ignoreUntilUp = _triggerVk;
        _state = State.Idle;
        _armed = false;
        _triggerVk = 0;
        return new VoiceHotkeyResult(consume, VoiceHotkeyAction.Cancel);
    }

    private void ResetLocked()
    {
        _state = State.Idle;
        _armed = false;
        _triggerVk = 0;
        _ignoreUntilUp = 0;
        _repeatVk = 0;
        _swallowTap = false;
    }

    private static bool IsHarmlessModifier(uint vk) =>
        vk is 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0x10 or 0x11;
}
