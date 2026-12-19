using BobIme.Shell.Interop;

namespace BobIme.Core.Tests;

/// <summary>保守语义闸门：只挡「没有 TextPattern 且控件类型明确非文本」的焦点，其余全部放行。</summary>
public class FocusGateTests
{
    private const int Button = 50000;
    private const int Calendar = 50001;
    private const int CheckBox = 50002;
    private const int Hyperlink = 50005;
    private const int Image = 50006;
    private const int ListItem = 50007;
    private const int MenuItem = 50011;
    private const int RadioButton = 50013;
    private const int TabItem = 50019;
    private const int Text = 50020;
    private const int TreeItem = 50024;
    private const int SplitButton = 50031;

    private const int ComboBox = 50003;
    private const int Edit = 50004;
    private const int List = 50008;
    private const int Custom = 50025;
    private const int Group = 50026;
    private const int DataItem = 50029;
    private const int Document = 50030;
    private const int Window = 50032;
    private const int Pane = 50033;
    private const int DataGrid = 50028;

    [Theory]
    [InlineData(Button)]
    [InlineData(Calendar)]
    [InlineData(CheckBox)]
    [InlineData(Hyperlink)]
    [InlineData(Image)]
    [InlineData(ListItem)]
    [InlineData(MenuItem)]
    [InlineData(RadioButton)]
    [InlineData(TabItem)]
    [InlineData(Text)]
    [InlineData(TreeItem)]
    [InlineData(SplitButton)]
    public void NonTextControlWithoutTextPattern_Blocks(int controlType) =>
        Assert.Equal(FocusVerdict.Block, FocusGate.Verdict(controlType, hasTextPattern: false));

    [Theory]
    [InlineData(Edit)]
    [InlineData(ComboBox)]
    [InlineData(Document)]
    [InlineData(Group)]
    [InlineData(Custom)]
    [InlineData(Pane)]
    [InlineData(Window)]
    [InlineData(List)]
    [InlineData(DataItem)]
    [InlineData(DataGrid)]
    public void TextCapableOrAmbiguousControl_Allows(int controlType) =>
        Assert.Equal(FocusVerdict.Allow, FocusGate.Verdict(controlType, hasTextPattern: false));

    [Theory]
    [InlineData(Button)]
    [InlineData(ListItem)]
    [InlineData(Text)] // 终端文本区：类型是 Text，但带 TextPattern
    public void TextPatternWins_OverControlType(int controlType) =>
        Assert.Equal(FocusVerdict.Allow, FocusGate.Verdict(controlType, hasTextPattern: true));

    [Fact]
    public void MissingControlType_IsUnknown() =>
        Assert.Equal(FocusVerdict.Unknown, FocusGate.Verdict(null, hasTextPattern: false));

    [Theory]
    [InlineData(0)]
    [InlineData(49999)]
    [InlineData(50041)]
    [InlineData(59999)]
    public void UnlistedControlType_Allows(int controlType) =>
        Assert.Equal(FocusVerdict.Allow, FocusGate.Verdict(controlType, hasTextPattern: false));

    [Fact]
    public void No_pending_probe_never_expires() =>
        Assert.False(FocusGate.PendingExpired(now: 100_000, pendingSince: 0));

    [Fact]
    public void Pending_probe_expires_after_unanswered_window()
    {
        const long start = 100_000;
        Assert.False(FocusGate.PendingExpired(start, start));
        Assert.False(FocusGate.PendingExpired(start + FocusGate.UnansweredMs - 1, start));
        Assert.True(FocusGate.PendingExpired(start + FocusGate.UnansweredMs, start));
        Assert.True(FocusGate.PendingExpired(start + FocusGate.UnansweredMs + 5_000, start));
    }
}
