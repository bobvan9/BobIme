using System.Runtime.InteropServices;
using BobIme.Shell.Interop;

namespace BobIme.Core.Tests;

/// <summary>
/// 钩子只跳过自家带标记的注入事件：远程控制软件（RustDesk 等）转发的键盘也带注入位，
/// 必须照常走进输入法，否则远程时打不出中文。
/// </summary>
public class HookInjectionTests
{
    private static nint Fire(
        LowLevelKeyboardHook hook, uint vk, nint extraInfo,
        uint flags = Native.LLKHF_INJECTED, int message = Native.WM_KEYDOWN, uint scan = 0x1E)
    {
        var raw = new Native.KBDLLHOOKSTRUCT
        {
            vkCode = vk,
            scanCode = scan,
            flags = flags,
            dwExtraInfo = extraInfo,
        };
        var memory = Marshal.AllocHGlobal(Marshal.SizeOf<Native.KBDLLHOOKSTRUCT>());
        try
        {
            Marshal.StructureToPtr(raw, memory, false);
            return hook.Proc(0, message, memory);
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    private static nint Physical(LowLevelKeyboardHook hook, uint vk, uint scan = 0x1E, bool up = false) =>
        Fire(hook, vk, 0, flags: 0,
            message: up ? Native.WM_KEYUP : Native.WM_KEYDOWN, scan: scan);

    private static nint Mouse(
        LowLevelKeyboardHook hook, int message, int x = 0, int y = 0)
    {
        var raw = new Native.MSLLHOOKSTRUCT { pt = new Native.POINT { X = x, Y = y } };
        var memory = Marshal.AllocHGlobal(Marshal.SizeOf<Native.MSLLHOOKSTRUCT>());
        try
        {
            Marshal.StructureToPtr(raw, memory, false);
            return hook.MouseProc(0, message, memory);
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    [Fact]
    public void Own_text_insertion_events_carry_the_self_tag_and_keep_unicode_flags()
    {
        var down = TextInserter.Key('中', down: true);
        var up = TextInserter.Key('中', down: false);

        Assert.Equal(1u, down.type);
        Assert.Equal((ushort)'中', down.U.ki.wScan);
        Assert.Equal(Native.SelfInjectedTag, down.U.ki.dwExtraInfo);
        Assert.Equal(Native.KEYEVENTF_UNICODE, down.U.ki.dwFlags);
        Assert.Equal(Native.SelfInjectedTag, up.U.ki.dwExtraInfo);
        Assert.Equal(Native.KEYEVENTF_UNICODE | Native.KEYEVENTF_KEYUP, up.U.ki.dwFlags);
    }

    [Fact]
    public void Own_clipboard_paste_events_are_tagged_ctrl_v_down_and_up()
    {
        var inputs = TextInserter.PasteInputs();

        Assert.Equal(4, inputs.Length);
        Assert.Equal([0xA2u, 0x56u, 0x56u, 0xA2u], inputs.Select(input => (uint)input.U.ki.wVk));
        Assert.Equal(
            [0u, 0u, Native.KEYEVENTF_KEYUP, Native.KEYEVENTF_KEYUP],
            inputs.Select(input => input.U.ki.dwFlags));
        Assert.All(inputs, input =>
        {
            Assert.Equal(1u, input.type);
            Assert.Equal(Native.SelfInjectedTag, input.U.ki.dwExtraInfo);
            Assert.NotEqual((ushort)0, input.U.ki.wScan);
        });
    }

    [Fact]
    public void Tagged_injected_event_passes_through_without_touching_the_ime()
    {
        var seen = new List<uint>();
        var hook = new LowLevelKeyboardHook
        {
            OnKeyDown = key =>
            {
                seen.Add(key.Vk);
                return true;
            },
        };

        var result = Fire(hook, 'A', Native.SelfInjectedTag);

        Assert.Equal(0, result);
        Assert.Empty(seen);
    }

    [Fact]
    public void Foreign_injected_letter_still_goes_through_the_ime()
    {
        var seen = new List<uint>();
        var hook = new LowLevelKeyboardHook
        {
            OnKeyDown = key =>
            {
                seen.Add(key.Vk);
                return true;
            },
        };

        var result = Fire(hook, 'A', 0);

        Assert.Equal(1, result);
        Assert.Equal(['A'], seen);
    }

    [Fact]
    public void Hardware_letter_still_goes_through_the_ime()
    {
        var seen = new List<uint>();
        var hook = new LowLevelKeyboardHook
        {
            OnKeyDown = key =>
            {
                seen.Add(key.Vk);
                return false;
            },
        };

        var result = Fire(hook, 'B', 0, flags: 0);

        Assert.Equal(0, result);
        Assert.Equal(['B'], seen);
    }

    [Fact]
    public void Plain_alt_combo_is_deferred_so_target_gets_no_alt_or_key()
    {
        const uint LAlt = 0xA4;
        const uint D = 0x44;
        var seen = new List<KeyEvent>();
        var replay = new List<(uint Vk, uint Scan, bool Down)>();
        var hook = new LowLevelKeyboardHook
        {
            DeferAlt = () => true,
            ReplayKey = (vk, scan, down) => replay.Add((vk, scan, down)),
            OnKeyDown = key =>
            {
                seen.Add(key);
                return key.Vk == D && key.Alt && !key.Ctrl && !key.Shift;
            },
        };

        Assert.Equal(1, Physical(hook, LAlt, 0x38));
        Assert.Equal(1, Physical(hook, D, 0x20));
        Assert.Equal(1, Physical(hook, D, 0x20, up: true));
        Assert.Equal(1, Physical(hook, LAlt, 0x38, up: true));

        Assert.Empty(replay);
        var combo = Assert.Single(seen, key => key.Vk == D);
        Assert.True(combo.Alt);
        Assert.False(combo.Ctrl);
        Assert.False(combo.Shift);
    }

    [Fact]
    public void Unmatched_alt_chord_replays_alt_down_before_passing_the_key()
    {
        const uint LAlt = 0xA4;
        const uint E = 0x45;
        var seen = new List<KeyEvent>();
        var replay = new List<(uint Vk, uint Scan, bool Down)>();
        var hook = new LowLevelKeyboardHook
        {
            DeferAlt = () => true,
            ReplayKey = (vk, scan, down) => replay.Add((vk, scan, down)),
            OnKeyDown = key =>
            {
                seen.Add(key);
                return false;
            },
        };

        Assert.Equal(1, Physical(hook, LAlt, 0x38));
        Assert.Equal(0, Physical(hook, E, 0x12));
        Assert.Equal(0, Physical(hook, E, 0x12, up: true));
        Assert.Equal(0, Physical(hook, LAlt, 0x38, up: true));

        var replayed = Assert.Single(replay);
        Assert.Equal((LAlt, 0x38u, true), replayed);
        Assert.True(seen.Single(key => key.Vk == E).Alt);
    }

    [Fact]
    public void Bare_alt_is_replayed_down_and_up_when_no_key_follows()
    {
        const uint LAlt = 0xA4;
        var replay = new List<(uint Vk, uint Scan, bool Down)>();
        var hook = new LowLevelKeyboardHook
        {
            DeferAlt = () => true,
            ReplayKey = (vk, scan, down) => replay.Add((vk, scan, down)),
            OnKeyDown = _ => false,
        };

        Assert.Equal(1, Physical(hook, LAlt, 0x38));
        Assert.Equal(1, Physical(hook, LAlt, 0x38, up: true));

        Assert.Equal([(LAlt, 0x38u, true), (LAlt, 0x38u, false)], replay);
    }

    [Fact]
    public void Claimed_alt_keeps_swallowing_repeats_after_alt_is_released()
    {
        const uint LAlt = 0xA4;
        const uint D = 0x44;
        var replay = new List<(uint Vk, uint Scan, bool Down)>();
        var hook = new LowLevelKeyboardHook
        {
            DeferAlt = () => true,
            ReplayKey = (vk, scan, down) => replay.Add((vk, scan, down)),
            OnKeyDown = key => key.Vk == D && key.Alt,
        };

        Assert.Equal(1, Physical(hook, LAlt, 0x38));
        Assert.Equal(1, Physical(hook, D, 0x20));
        Assert.Equal(1, Physical(hook, LAlt, 0x38, up: true));
        Assert.Equal(1, Physical(hook, D, 0x20));
        Assert.Equal(1, Physical(hook, D, 0x20, up: true));

        Assert.Empty(replay);
    }

    [Fact]
    public void Ctrl_plus_alt_combo_matches_without_the_altdown_flag_and_skips_deferral()
    {
        const uint LCtrl = 0xA2;
        const uint LAlt = 0xA4;
        const uint A = 0x41;
        var seen = new List<KeyEvent>();
        var replay = new List<(uint Vk, uint Scan, bool Down)>();
        var hook = new LowLevelKeyboardHook
        {
            DeferAlt = () => true,
            ReplayKey = (vk, scan, down) => replay.Add((vk, scan, down)),
            OnKeyDown = key =>
            {
                seen.Add(key);
                return key.Vk == A && key.Ctrl && key.Alt;
            },
        };

        Assert.Equal(0, Physical(hook, LCtrl, 0x1D));
        Assert.Equal(0, Physical(hook, LAlt, 0x38));
        Assert.Equal(1, Physical(hook, A, 0x1E));
        Assert.Equal(1, Physical(hook, A, 0x1E, up: true));
        Assert.Equal(0, Physical(hook, LAlt, 0x38, up: true));
        Assert.Equal(0, Physical(hook, LCtrl, 0x1D, up: true));

        Assert.Empty(replay);
        Assert.True(seen.Single(key => key.Vk == A).Alt);
        Assert.True(seen.Single(key => key.Vk == A).Ctrl);
    }

    [Fact]
    public void Alt_shift_releases_alt_before_passing_shift_when_shift_is_not_part_of_a_shortcut()
    {
        const uint LAlt = 0xA4;
        const uint LShift = 0xA0;
        var replay = new List<(uint Vk, uint Scan, bool Down)>();
        var hook = new LowLevelKeyboardHook
        {
            DeferAlt = () => true,
            DeferAltWithShift = () => false,
            ReplayKey = (vk, scan, down) => replay.Add((vk, scan, down)),
            OnKeyDown = _ => false,
        };

        Assert.Equal(1, Physical(hook, LAlt, 0x38));
        Assert.Empty(replay);
        Assert.Equal(0, Physical(hook, LShift, 0x2A));
        Assert.Equal([(LAlt, 0x38u, true)], replay);
        Assert.Equal(0, Physical(hook, LShift, 0x2A, up: true));
        Assert.Equal(0, Physical(hook, LAlt, 0x38, up: true));
        Assert.Single(replay);
    }

    [Fact]
    public void Shifted_alt_combo_keeps_alt_deferred_for_the_main_key()
    {
        const uint LAlt = 0xA4;
        const uint LShift = 0xA0;
        const uint D = 0x44;
        var seen = new List<KeyEvent>();
        var replay = new List<(uint Vk, uint Scan, bool Down)>();
        var hook = new LowLevelKeyboardHook
        {
            DeferAlt = () => true,
            DeferAltWithShift = () => true,
            ReplayKey = (vk, scan, down) => replay.Add((vk, scan, down)),
            OnKeyDown = key =>
            {
                seen.Add(key);
                return key.Vk == D && key.Alt && key.Shift;
            },
        };

        Assert.Equal(1, Physical(hook, LAlt, 0x38));
        Assert.Equal(0, Physical(hook, LShift, 0x2A));
        Assert.Equal(1, Physical(hook, D, 0x20));
        Assert.Equal(0, Physical(hook, LShift, 0x2A, up: true));
        Assert.Equal(1, Physical(hook, D, 0x20, up: true));
        Assert.Equal(1, Physical(hook, LAlt, 0x38, up: true));

        Assert.Empty(replay);
        var combo = Assert.Single(seen, key => key.Vk == D);
        Assert.True(combo.Alt);
        Assert.True(combo.Shift);
    }

    [Fact]
    public void Mouse_press_while_alt_is_deferred_replays_alt_down_before_the_mouse_event()
    {
        const uint LAlt = 0xA4;
        var replay = new List<(uint Vk, uint Scan, bool Down)>();
        var hook = new LowLevelKeyboardHook
        {
            DeferAlt = () => true,
            ReplayKey = (vk, scan, down) => replay.Add((vk, scan, down)),
            OnKeyDown = _ => false,
        };

        Assert.Equal(1, Physical(hook, LAlt, 0x38));
        Assert.Equal(0, hook.MouseProc(0, Native.WM_LBUTTONDOWN, 0));
        Assert.Equal([(LAlt, 0x38u, true)], replay);
        Assert.Equal(0, Physical(hook, LAlt, 0x38, up: true));
        Assert.Single(replay);
    }

    [Fact]
    public void Mouse_button_down_reports_screen_position_but_wheel_and_missing_payload_do_not()
    {
        var clicks = new List<(int X, int Y)>();
        var hook = new LowLevelKeyboardHook
        {
            OnKeyDown = _ => false,
            OnMouseDown = (x, y) => clicks.Add((x, y)),
        };

        Assert.Equal(0, Mouse(hook, Native.WM_LBUTTONDOWN, 120, 80));
        Assert.Equal(0, Mouse(hook, Native.WM_RBUTTONDOWN, -20, 40));
        Assert.Equal(0, Mouse(hook, Native.WM_XBUTTONDOWN, 5, 6));
        Assert.Equal(0, Mouse(hook, Native.WM_MOUSEWHEEL, 300, 300));
        Assert.Equal(0, hook.MouseProc(0, Native.WM_LBUTTONDOWN, 0));

        Assert.Equal([(120, 80), (-20, 40), (5, 6)], clicks);
    }

    [Fact]
    public void Swallowed_key_recovers_when_its_keyup_was_missed()
    {
        const uint D = 0x44;
        var seen = new List<uint>();
        var hook = new LowLevelKeyboardHook
        {
            OnKeyDown = key =>
            {
                seen.Add(key.Vk);
                return key.Vk == D;
            },
        };
        var now = 10_000L;
        hook.Clock = () => now;

        // D 按下被吞掉，抬起没传到钩子。
        Assert.Equal(1, Physical(hook, D, 0x20));

        // 自动连发间隔内继续吞，不再进 OnKeyDown。
        now += 300;
        Assert.Equal(1, Physical(hook, D, 0x20));
        Assert.Single(seen);

        // 远超过连发间隔的同键按下是上一次抬起丢了之后的新按下，放回 OnKeyDown 正常判定。
        now += 1500;
        Assert.Equal(1, Physical(hook, D, 0x20));
        Assert.Equal(2, seen.Count);

        // 新按下之后的连发仍吞；抬起送到后照常走新按下。
        now += 100;
        Assert.Equal(1, Physical(hook, D, 0x20));
        Assert.Equal(2, seen.Count);
        Assert.Equal(1, Physical(hook, D, 0x20, up: true));
        Assert.Equal(1, Physical(hook, D, 0x20));
        Assert.Equal(3, seen.Count);
    }
}
