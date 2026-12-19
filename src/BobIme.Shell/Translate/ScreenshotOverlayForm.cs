using System.Drawing.Drawing2D;

namespace BobIme.Shell.Translate;

/// <summary>
/// 截图翻译的框选层：先把整个虚拟桌面拍好的底图铺满屏幕，压暗后用鼠标框出一块亮区，松开就交出去。
/// Esc、右键、Alt+Tab 或失去焦点都算取消。窗口自己拿焦点（为了接 Esc），关掉后还回去。
/// </summary>
internal sealed class ScreenshotOverlayForm : Form
{
    private const int MinDrag = 8;
    private const string HintText = "拖动鼠标框选要翻译的区域　Esc / 右键取消";
    private static readonly Color DimColor = Color.FromArgb(0x66, 0x00, 0x00, 0x00);
    private static readonly Color HintFill = Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF);
    private static readonly Color HintBorder = Color.FromArgb(0x26, 0x1F, 0x1F, 0x1F);
    private static readonly Color HintShadow = Color.FromArgb(0x3D, 0x00, 0x00, 0x00);
    private static readonly StringFormat Typographic = CreateTypographic();

    private readonly Bitmap _shot;
    private readonly Rectangle _screenBounds;
    private readonly Font _hintFont = TranslateUi.BodyFont();
    private Point _start;
    private Rectangle _selection;
    private bool _dragging;
    private bool _done;

    /// <summary>框好了：参数是选区（本窗口客户区坐标，1:1 对应底图）。</summary>
    public event Action<Rectangle>? Selected;

    /// <summary>取消了（Esc、右键、失去焦点）。</summary>
    public event Action? Cancelled;

    public ScreenshotOverlayForm(Bitmap shot, Rectangle screenBounds)
    {
        _shot = shot;
        _screenBounds = screenBounds;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = screenBounds;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        Text = "截图翻译";
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.Black;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        WindowFocus.Force(this);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.DrawImageUnscaled(_shot, 0, 0);
        using (var dim = new SolidBrush(DimColor))
        {
            g.FillRectangle(dim, ClientRectangle);
        }

        if (!_selection.IsEmpty)
        {
            g.DrawImage(_shot, _selection, _selection, GraphicsUnit.Pixel);
            using var pen = new Pen(TranslateUi.AccentColor, 2f);
            g.DrawRectangle(pen, _selection.X, _selection.Y, _selection.Width - 1, _selection.Height - 1);
        }

        DrawHint(g);
    }

    private void DrawHint(Graphics g)
    {
        var state = g.Save();
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        var measured = g.MeasureString(HintText, _hintFont, new PointF(0, 0), Typographic);
        var lineHeight = _hintFont.GetHeight(g);
        const int padX = 14;
        const int padY = 8;
        var width = (int)MathF.Ceiling(measured.Width) + padX * 2;
        var height = (int)MathF.Ceiling(lineHeight) + padY * 2;
        var primary = Screen.PrimaryScreen?.Bounds ?? _screenBounds;
        var centerX = primary.Left + primary.Width / 2 - _screenBounds.Left;
        var x = Math.Clamp(centerX - width / 2, 16, Math.Max(16, ClientSize.Width - width - 16));
        var y = Math.Max(16, primary.Top - _screenBounds.Top + 24);
        var pill = new Rectangle(x, y, width, height);
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var shadowPath = RoundedRect(new Rectangle(pill.X, pill.Y + 2, pill.Width, pill.Height), 8))
        using (var shadow = new SolidBrush(HintShadow))
        {
            g.FillPath(shadow, shadowPath);
        }

        using (var path = RoundedRect(pill, 8))
        {
            using (var background = new SolidBrush(HintFill))
            {
                g.FillPath(background, path);
            }

            using (var border = new Pen(HintBorder, 1f))
            {
                g.DrawPath(border, path);
            }
        }

        g.SmoothingMode = smoothing;
        using var ink = new SolidBrush(TranslateUi.InkColor);
        var textTop = pill.Y + (pill.Height - lineHeight) / 2f;
        g.DrawString(HintText, _hintFont, ink, pill.X + padX, textTop, Typographic);
        g.Restore(state);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hintFont.Dispose();
        }

        base.Dispose(disposing);
    }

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

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right)
        {
            Cancel();
            return;
        }

        if (e.Button == MouseButtons.Left)
        {
            _dragging = true;
            _start = e.Location;
            _selection = Rectangle.Empty;
            Capture = true;
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging)
        {
            return;
        }

        _selection = SelectionFrom(e.Location);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !_dragging)
        {
            return;
        }

        _dragging = false;
        Capture = false;
        _selection = SelectionFrom(e.Location);
        if (_selection.Width >= MinDrag && _selection.Height >= MinDrag)
        {
            Finish();
        }
        else
        {
            _selection = Rectangle.Empty;
            Invalidate();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            Cancel();
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!_done)
        {
            Cancel();
        }
    }

    private Rectangle SelectionFrom(Point current)
    {
        var bounds = ClientRectangle;
        var x1 = Math.Clamp(Math.Min(_start.X, current.X), 0, bounds.Width);
        var x2 = Math.Clamp(Math.Max(_start.X, current.X), 0, bounds.Width);
        var y1 = Math.Clamp(Math.Min(_start.Y, current.Y), 0, bounds.Height);
        var y2 = Math.Clamp(Math.Max(_start.Y, current.Y), 0, bounds.Height);
        return new Rectangle(x1, y1, x2 - x1, y2 - y1);
    }

    private void Finish()
    {
        if (_done)
        {
            return;
        }

        _done = true;
        Selected?.Invoke(_selection);
    }

    private void Cancel()
    {
        if (_done)
        {
            return;
        }

        _done = true;
        Cancelled?.Invoke();
    }
}
