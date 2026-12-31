namespace BobIme.Shell.Interop;

internal static class TextInserter
{
    private const ushort VkLControl = 0xA2;
    private const ushort VkV = 0x56;

    /// <summary>用 SendInput 的 Unicode 事件送字，绕开键盘布局，中英文标点都能原样进目标程序。返回系统实际接收的事件数。</summary>
    public static uint SendText(string text)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        var inputs = new List<Native.INPUT>(text.Length * 2);
        for (var i = 0; i < text.Length;)
        {
            // 增补字符占两个 UTF-16 单元，要一起按下再一起抬起，目标程序才认得。
            var units = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;
            for (var k = 0; k < units; k++)
            {
                inputs.Add(Key(text[i + k], down: true));
            }

            for (var k = units - 1; k >= 0; k--)
            {
                inputs.Add(Key(text[i + k], down: false));
            }

            i += units;
        }

        var sent = Native.SendInput((uint)inputs.Count, [.. inputs], Native.INPUT.Size);
        if (sent != (uint)inputs.Count)
        {
            // 目标程序比我们权限高（UIPI）或者带注入防护时，系统只收走一部分事件，回来的是收走的条数。
            // 以前不看返回值，用户看到的就是「字没了，也没有任何解释」，日志里连一句都查不到。
            InputLog.Write($"上屏被拦：要送 {inputs.Count} 个按键事件，系统只收下 {sent} 个。");
        }

        return sent;
    }

    /// <summary>发一组带自发标记的 Ctrl+V，让远程控制查看窗把剪贴板里的文字粘到被控端。</summary>
    public static uint SendPaste()
    {
        var inputs = PasteInputs();
        return Native.SendInput((uint)inputs.Length, inputs, Native.INPUT.Size);
    }

    internal static Native.INPUT[] PasteInputs() =>
    [
        VirtualKey(VkLControl, down: true),
        VirtualKey(VkV, down: true),
        VirtualKey(VkV, down: false),
        VirtualKey(VkLControl, down: false),
    ];

    internal static Native.INPUT Key(char unit, bool down) => new()
    {
        type = 1,
        U = new Native.INPUTUNION
        {
            ki = new Native.KEYBDINPUT
            {
                wScan = unit,
                dwFlags = Native.KEYEVENTF_UNICODE | (down ? 0 : Native.KEYEVENTF_KEYUP),
                dwExtraInfo = Native.SelfInjectedTag,
            },
        },
    };

    internal static Native.INPUT VirtualKey(ushort vk, bool down) => new()
    {
        type = 1,
        U = new Native.INPUTUNION
        {
            ki = new Native.KEYBDINPUT
            {
                wVk = vk,
                wScan = (ushort)Native.MapVirtualKeyW(vk, 0),
                dwFlags = down ? 0 : Native.KEYEVENTF_KEYUP,
                dwExtraInfo = Native.SelfInjectedTag,
            },
        },
    };
}
