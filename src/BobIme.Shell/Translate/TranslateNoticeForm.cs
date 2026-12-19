using System.Drawing;
using System.Drawing.Drawing2D;

namespace BobIme.Shell.Translate;

/// <summary>
/// 截图翻译的小提示条（缺 API Key、截屏失败等还没开出结果块时的说明；翻译进行中出错都在结果块里显示）：无边框置顶的小胶囊，停在框选区域上方中间或者鼠标旁边，
/// 点一下或 Esc 关闭，不因失去焦点而关闭。自己拿焦点，挂到钩子的临时放行名单上。
/// </summary>
internal sealed class TranslateNoticeForm : Form
{
    private readonly Rectangle? _anchor;
    private readonly Font _font;
    private readonly bool _error;

    public TranslateNoticeForm(string text, bool error, Rectangle? anchor)
    {
        _anchor = anchor;
        _error = error;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = true;
        BackColor = error ? Color.FromArgb(0xFF, 0xF4, 0xF3) : Color.White;
        Padding = new Padding(16, 10, 16, 10);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _font = TranslateUi.BodyFont();
        var label = new Label
        {
            Text = text,
            AutoSize = true,
            MaximumSize = new Size(460, 0),
            ForeColor = error ? TranslateUi.ErrorColor : TranslateUi.InkColor,
            Font = _font,
            Margin = Padding.Empty,
            BackColor = Color.Transparent,
            UseMnemonic = false,
        };
        Controls.Add(label);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var screen = SystemInformation.VirtualScreen;
        int x;
        int y;
        if (_anchor is Rectangle region && !region.IsEmpty)
        {
            x = region.Left + (region.Width - Width) / 2;
            y = region.Top + 16;
        }
        else
        {
            var cursor = Cursor.Position;
            x = cursor.X - Width / 2;
            y = cursor.Y + 24;
        }

        var maxX = Math.Max(screen.Left + 8, screen.Right - Width - 8);
        var maxY = Math.Max(screen.Top + 8, screen.Bottom - Height - 8);
        Location = new Point(
            Math.Clamp(x, screen.Left + 8, maxX),
            Math.Clamp(y, screen.Top + 8, maxY));
        using var rounded = RoundedRect(new Rectangle(0, 0, Width, Height), 8);
        Region = new Region(rounded);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var border = new Pen(
            _error ? Color.FromArgb(0x4D, 0xB4, 0x23, 0x18) : Color.FromArgb(0x26, 0x1F, 0x1F, 0x1F),
            1f);
        using var path = RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 8);
        e.Graphics.DrawPath(border, path);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        WindowFocus.Force(this);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            Close();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _font.Dispose();
        }
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
