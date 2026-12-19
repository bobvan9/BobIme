namespace BobIme.Shell.Interop;

/// <summary>语义闸门对当前焦点的判定。</summary>
internal enum FocusVerdict
{
    /// <summary>按输入对象对待：照常组码出候选（有 TextPattern，或控件类型不是明确的非文本控件）。</summary>
    Allow,

    /// <summary>焦点明确落在不收文本的控件上（按钮、列表项、超链接……）：按键放行、不组码不出候选。</summary>
    Block,

    /// <summary>问不出来（取不到焦点元素或控件类型）：按下放行处理，只挡说得死的。</summary>
    Unknown,
}

/// <summary>
/// 保守的语义闸门判据：只看 UIA 的焦点元素有没有 TextPattern、ControlType 是什么。
/// 判据做成纯函数，单测直接喂控件类型；问 UIA 的活在 <see cref="FocusProbe"/>。
/// </summary>
internal static class FocusGate
{
    /// <summary>
    /// 只收职责就是点按、选择、导航的控件类型（UIA_ControlTypeIds）。没列进来的都放行：
    /// Edit / ComboBox / Document 这些本身能收文本，DataItem（Excel 选中单元格后直接打字）、
    /// List / DataGrid / Table 这些可能收文本，Pane / Custom / Window / Group 说不准。
    /// </summary>
    private static readonly HashSet<int> NonTextControlTypes =
    [
        50000, // Button
        50001, // Calendar
        50002, // CheckBox
        50005, // Hyperlink
        50006, // Image
        50007, // ListItem
        50009, // Menu
        50010, // MenuBar
        50011, // MenuItem
        50012, // ProgressBar
        50013, // RadioButton
        50014, // ScrollBar
        50015, // Slider
        50016, // Spinner
        50017, // StatusBar
        50018, // Tab
        50019, // TabItem
        50020, // Text：只挡没有 TextPattern 的，终端这类文本区带 TextPattern 会先被放行
        50021, // ToolBar
        50022, // ToolTip
        50023, // Tree
        50024, // TreeItem
        50027, // Thumb
        50031, // SplitButton
        50034, // Header
        50035, // HeaderItem
        50037, // TitleBar
        50038, // Separator
        50040, // AppBar
    ];

    /// <summary>
    /// 挂着的焦点询问最多等这么久：超过后非文本闸按放行处理，免得一次问不到（卡在目标进程的 UIA 调用上、
    /// 或者答案在天上丢了）把人一直锁在非文本态里，非得点一次托盘再点回来才松。
    /// </summary>
    internal const long UnansweredMs = 2000;

    /// <summary>挂着的询问是不是已经等到头；<paramref name="pendingSince"/> 为 0 表示眼下没有悬着的询问。</summary>
    public static bool PendingExpired(long now, long pendingSince) =>
        pendingSince != 0 && now - pendingSince >= UnansweredMs;

    /// <summary>
    /// 有 TextPattern 一律放行；没有 TextPattern 时只有 ControlType 明确落在非文本集合里才 Block，
    /// 其它一律 Allow，读不到控件类型算 Unknown（也是放行）。宁可漏挡，也不把正常打字对象关在外面。
    /// </summary>
    public static FocusVerdict Verdict(int? controlType, bool hasTextPattern)
    {
        if (hasTextPattern)
        {
            return FocusVerdict.Allow;
        }

        if (controlType is null)
        {
            return FocusVerdict.Unknown;
        }

        return NonTextControlTypes.Contains(controlType.Value) ? FocusVerdict.Block : FocusVerdict.Allow;
    }
}
