using System.Runtime.InteropServices;

namespace BobIme.Shell.Translate;

/// <summary>翻译系列窗口（翻译窗口、覆盖层、提示条）共用的观感：配色、字体，以及「复制译文」的已复制反馈。</summary>
internal static class TranslateUi
{
    public static readonly Color WindowColor = Color.FromArgb(0xF2, 0xF4, 0xF8);
    public static readonly Color InkColor = Color.FromArgb(0x1F, 0x1F, 0x1F);
    public static readonly Color HintColor = Color.FromArgb(0x6E, 0x76, 0x81);
    public static readonly Color PlaceholderColor = Color.FromArgb(0x98, 0xA2, 0xB3);
    public static readonly Color ErrorColor = Color.FromArgb(0xB4, 0x23, 0x18);
    public static readonly Color OkColor = Color.FromArgb(0x10, 0x7C, 0x10);
    public static readonly Color AccentColor = Color.FromArgb(0x0F, 0x6C, 0xBD);
    public static readonly Color AccentHoverColor = Color.FromArgb(0x0C, 0x5A, 0xA0);
    public static readonly Color AccentPressedColor = Color.FromArgb(0x0A, 0x4A, 0x85);
    public static readonly Color CardBorderColor = Color.FromArgb(0xE3, 0xE7, 0xEE);
    public static readonly Color ControlBorderColor = Color.FromArgb(0xD8, 0xDE, 0xE7);

    public static Font BodyFont() => new("Microsoft YaHei UI", 9.75f);

    public static Font BoldFont() => new("Microsoft YaHei UI", 9.75f, FontStyle.Bold);

    public static Font ContentFont() => new("Microsoft YaHei UI", 10.5f);

    public static Font TitleFont() => new("Microsoft YaHei UI", 12f, FontStyle.Bold);

    public static Font SmallFont() => new("Microsoft YaHei UI", 8.5f);

    public static Font BadgeFont() => new("Microsoft YaHei UI", 9f, FontStyle.Bold);

    /// <summary>把译文放进剪贴板并让按钮显示「已复制」（由调用方的计时器改回去）；剪贴板被别的程序占着时返回 false。</summary>
    public static bool CopyText(TextBoxBase output, Control button, System.Windows.Forms.Timer timer)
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
