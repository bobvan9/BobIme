using System.Runtime.InteropServices;

namespace BobIme.Shell.Translate;

/// <summary>翻译窗口（以及覆盖层、提示条）用的观感：配色、字体、文本框样式，以及「复制译文」的已复制反馈。</summary>
internal static class TranslateUi
{
    public static readonly Color PanelColor = Color.FromArgb(0xF9, 0xF9, 0xF9);
    public static readonly Color InkColor = Color.FromArgb(0x1F, 0x1F, 0x1F);
    public static readonly Color HintColor = Color.FromArgb(0x6E, 0x76, 0x81);
    public static readonly Color ErrorColor = Color.FromArgb(0xB4, 0x23, 0x18);
    public static readonly Color OkColor = Color.FromArgb(0x10, 0x7C, 0x10);
    public static readonly Color AccentColor = Color.FromArgb(0x0F, 0x6C, 0xBD);

    public static Font BodyFont() => new("Microsoft YaHei UI", 9.75f);

    public static Font BoldFont() => new("Microsoft YaHei UI", 9.75f, FontStyle.Bold);

    public static Font ContentFont() => new("Microsoft YaHei UI", 10.5f);

    public static TextBox Box(bool readOnly, Font font) => new()
    {
        Multiline = true,
        ReadOnly = readOnly,
        ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill,
        BackColor = readOnly ? PanelColor : Color.White,
        ForeColor = InkColor,
        BorderStyle = BorderStyle.FixedSingle,
        Font = font,
        AcceptsReturn = true,
        AcceptsTab = false,
    };

    public static Label SectionLabel(string text, Font boldFont) => new()
    {
        Text = text,
        AutoSize = true,
        Font = boldFont,
        ForeColor = HintColor,
        Margin = new Padding(2, 6, 0, 3),
    };

    /// <summary>把译文放进剪贴板并让按钮显示「已复制」（由调用方的计时器改回去）；剪贴板被别的程序占着时返回 false。</summary>
    public static bool CopyText(TextBox output, Button button, System.Windows.Forms.Timer timer)
    {
        if (output.Text.Length == 0)
        {
            return false;
        }

        try
        {
            Clipboard.SetText(output.Text);
        }
        catch (ExternalException)
        {
            return false;
        }

        button.Text = "已复制";
        timer.Stop();
        timer.Start();
        return true;
    }
}
