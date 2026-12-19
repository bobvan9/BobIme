using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace BobIme.Shell.Translate;

/// <summary>
/// 路线一的结果层：把框选的截图原样铺在框选区域上，每个文字块先用采样到的背景色盖掉原文、再按估算字号画译文；
/// 点某块文字复制它的译文，Ctrl+C 或右上角「复制全部」复制全部译文，Esc、右键关闭。
/// 自己拿焦点（为了接 Esc / Ctrl+C），挂到钩子的临时放行名单上，不因失去焦点而关闭。
/// 传进来的框选位图归它所有，关掉时释放。
/// </summary>
internal sealed class TranslateOverlayForm : Form
{
    private const string HintText = "点击某块文字复制译文　Esc / 右键关闭";
    private const string HintTextShort = "点击复制译文　Esc 关闭";
    private const string CopyAllText = "复制全部";
    private const int ToastMs = 1800;
    private const int PillPadX = 12;
    private const int PillPadY = 6;
    private const int PillTop = 10;
    private const int NarrowWidth = 560;
    private const int MinColorDelta = 90;

    private static readonly Color PillColor = Color.FromArgb(0xE8, 0x1F, 0x1F, 0x1F);
    private static readonly Color ToastErrorColor = Color.FromArgb(0xFF, 0xC7, 0xBF);
    private static readonly StringFormat Typographic = CreateTypographic();

    private readonly Bitmap _crop;
    private readonly List<TranslateBlock> _drawable;
    private readonly List<DrawnBlock> _drawn = new();
    private readonly Dictionary<(int HalfPx, bool Bold), Font> _fonts = new();
    private readonly Font _pillFont = TranslateUi.BodyFont();
    private readonly System.Windows.Forms.Timer _toastTimer = new() { Interval = ToastMs };
    private string? _toast;
    private bool _toastError;
    private Rectangle _hintPill;
    private string _hintPillText = "";
    private bool _hintPillError;
    private Rectangle _copyAllRect;
    private bool _copyAllVisible;

    private sealed record DrawnBlock(
        TranslateBlock Block,
        RectangleF Cover,
        RectangleF Box,
        Color Background,
        Color Foreground,
        Font Font,
        IReadOnlyList<string> Lines,
        float LineHeight,
        float TextLeft,
        float TextTop);

    public TranslateOverlayForm(Bitmap crop, Rectangle screenBounds, IReadOnlyList<TranslateBlock> drawableBlocks)
    {
        _crop = crop;
        _drawable = new List<TranslateBlock>(drawableBlocks);
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = screenBounds;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        Text = "截图翻译";
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.Black;
        PrepareLayout();
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            _toast = null;
            Invalidate();
        };
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        WindowFocus.Force(this);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.DrawImageUnscaled(_crop, 0, 0);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        foreach (var block in _drawn)
        {
            using (var cover = new SolidBrush(block.Background))
            {
                g.FillRectangle(cover, block.Cover);
            }

            var state = g.Save();
            g.SetClip(block.Box, CombineMode.Intersect);
            using (var ink = new SolidBrush(block.Foreground))
            {
                var y = block.TextTop;
                foreach (var line in block.Lines)
                {
                    g.DrawString(line, block.Font, ink, block.TextLeft, y, Typographic);
                    y += block.LineHeight;
                }
            }

            g.Restore(state);
        }

        DrawPills(g);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right)
        {
            Close();
            return;
        }

        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        if (_copyAllVisible && _copyAllRect.Contains(e.Location))
        {
            CopyAll();
            return;
        }

        var index = TranslateLayout.BlockAt(_drawable, _crop.Size, e.Location);
        if (index >= 0)
        {
            CopyBlock(_drawable[index]);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var over = (_copyAllVisible && _copyAllRect.Contains(e.Location))
            || TranslateLayout.BlockAt(_drawable, _crop.Size, e.Location) >= 0;
        var wanted = over ? Cursors.Hand : Cursors.Default;
        if (Cursor != wanted)
        {
            Cursor = wanted;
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

        if (e.Control && e.KeyCode == Keys.C)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            CopyAll();
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _toastTimer.Dispose();
            _crop.Dispose();
            _pillFont.Dispose();
            foreach (var font in _fonts.Values)
            {
                font.Dispose();
            }

            _fonts.Clear();
        }

        base.Dispose(disposing);
    }

    private void PrepareLayout()
    {
        using var g = Graphics.FromImage(_crop);
        var imageBounds = new RectangleF(0, 0, _crop.Width, _crop.Height);
        foreach (var block in _drawable)
        {
            var rect = block.ToPixelRect(_crop.Size);
            var box = RectangleF.Intersect(rect, imageBounds);
            if (box.Width < 2f || box.Height < 2f)
            {
                continue;
            }

            var cover = RectangleF.Intersect(RectangleF.Inflate(rect, TranslateLayout.CoverInflate, TranslateLayout.CoverInflate), imageBounds);
            var background = TranslateLayout.SampleBackground(_crop, Rectangle.Round(rect)) ?? block.BackgroundColor ?? Color.White;
            var foreground = block.TextColor is Color guessed && ColorDelta(guessed, background) >= MinColorDelta
                ? guessed
                : TranslateLayout.ContrastColor(background);
            var bold = block.Bold;
            var start = TranslateLayout.StartFontPx(block, _crop.Size);
            var lineHeightAtStart = Math.Max(1f, MeasureLine(g, "国Ag", start, bold).Height);
            var maxLines = Math.Clamp((int)MathF.Round(box.Height / lineHeightAtStart), TranslateLayout.MaxLines, TranslateLayout.MaxLinesCap);
            var fit = TranslateLayout.FitText(
                block.Translation,
                new SizeF(box.Width, box.Height),
                start,
                (text, px) => MeasureLine(g, text, px, bold),
                maxLines);
            var font = FontFor(fit.FontPx, bold);
            var lineHeight = font.GetHeight(g);
            var textTop = box.Top + Math.Max(0f, (box.Height - lineHeight * fit.Lines.Count) / 2f);
            _drawn.Add(new DrawnBlock(block, cover, box, background, foreground, font, fit.Lines, lineHeight, box.Left, textTop));
        }
    }

    private SizeF MeasureLine(Graphics g, string text, float px, bool bold)
    {
        var font = FontFor(px, bold);
        var measured = g.MeasureString(text, font, new PointF(0, 0), Typographic);
        return new SizeF(measured.Width, font.GetHeight(g));
    }

    private Font FontFor(float px, bool bold)
    {
        var half = Math.Max(8, (int)MathF.Round(px * 2f));
        var key = (HalfPx: half, Bold: bold);
        if (!_fonts.TryGetValue(key, out var font))
        {
            font = new Font("Microsoft YaHei UI", half / 2f, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            _fonts[key] = font;
        }

        return font;
    }

    private void DrawPills(Graphics g)
    {
        LayoutPills(g);
        DrawPill(g, _hintPill, _hintPillText, _hintPillError ? ToastErrorColor : Color.White);
        if (_copyAllVisible)
        {
            DrawPill(g, _copyAllRect, CopyAllText, Color.White);
        }
    }

    private void LayoutPills(Graphics g)
    {
        var hint = _toast ?? (ClientSize.Width >= NarrowWidth ? HintText : HintTextShort);
        var hintSize = MeasurePill(g, hint);
        var hintWidth = hintSize.Width + PillPadX * 2;
        var hintHeight = hintSize.Height + PillPadY * 2;
        var hintX = Math.Max(8, (ClientSize.Width - hintWidth) / 2);
        _hintPill = new Rectangle(hintX, PillTop, hintWidth, hintHeight);
        _hintPillText = hint;
        _hintPillError = _toastError && _toast is not null;

        var allSize = MeasurePill(g, CopyAllText);
        var allWidth = allSize.Width + PillPadX * 2;
        var allHeight = allSize.Height + PillPadY * 2;
        _copyAllRect = new Rectangle(Math.Max(8, ClientSize.Width - allWidth - PillPadX), PillTop, allWidth, allHeight);
        _copyAllVisible = ClientSize.Width >= NarrowWidth
            && !_copyAllRect.IntersectsWith(Rectangle.Inflate(_hintPill, PillPadX, 0));
    }

    private Size MeasurePill(Graphics g, string text) =>
        TextRenderer.MeasureText(g, text, _pillFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

    private void DrawPill(Graphics g, Rectangle pill, string text, Color foreColor)
    {
        using (var background = new SolidBrush(PillColor))
        using (var path = RoundedRect(pill, 8))
        {
            g.FillPath(background, path);
        }

        TextRenderer.DrawText(g, text, _pillFont, new Point(pill.X + PillPadX, pill.Y + PillPadY), foreColor, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }

    private void CopyBlock(TranslateBlock block)
    {
        try
        {
            Clipboard.SetText(block.Translation);
            ShowToast("已复制：" + TranslateLog.Clip(block.Translation, 24), error: false);
        }
        catch (ExternalException)
        {
            ShowToast("复制失败：剪贴板被别的程序占用了", error: true);
        }
    }

    private void CopyAll()
    {
        var all = string.Join("\n", _drawable.ConvertAll(block => block.Translation));
        if (all.Length == 0)
        {
            return;
        }

        try
        {
            Clipboard.SetText(all);
            ShowToast("已复制全部译文", error: false);
        }
        catch (ExternalException)
        {
            ShowToast("复制失败：剪贴板被别的程序占用了", error: true);
        }
    }

    private void ShowToast(string text, bool error)
    {
        _toast = text;
        _toastError = error;
        _toastTimer.Stop();
        _toastTimer.Start();
        Invalidate();
    }

    private static int ColorDelta(Color a, Color b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    private static StringFormat CreateTypographic()
    {
        var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= StringFormatFlags.NoWrap;
        return format;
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
