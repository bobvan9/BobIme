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
        uint flags = Native.LLKHF_INJECTED, int message = Native.WM_KEYDOWN)
    {
        var raw = new Native.KBDLLHOOKSTRUCT
        {
            vkCode = vk,
            scanCode = 0x1E,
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
}
