using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace BobIme.Shell.Translate;

/// <summary>翻译窗口自定义控件共用的绘图小件。</summary>
internal static class TranslateDraw
{
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 0x0002;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, int msg, nint wParam, nint lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    /// <summary>Win11 的圆角窗口偏好（DWMWA_WINDOW_CORNER_PREFERENCE / DWMWCP_ROUND）；老系统返回 false。</summary>
    public static bool TryRoundCorners(Form form)
    {
        if (!form.IsHandleCreated)
        {
            return false;
        }

        var round = 2;
        return DwmSetWindowAttribute(form.Handle, 33, ref round, sizeof(int)) == 0;
    }

    public static void BeginWindowDrag(nint formHandle)
    {
        ReleaseCapture();
        SendMessageW(formHandle, WmNcLButtonDown, HtCaption, 0);
    }

    public static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var max = Math.Min(bounds.Width, bounds.Height) / 2f;
        radius = Math.Max(0f, Math.Min(radius, max));
        if (radius <= 0.01f)
        {
            path.AddRectangle(bounds);
            return path;
        }

        var d = radius * 2f;
        path.AddArc(bounds.X, bounds.Y, d, d, 180f, 90f);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270f, 90f);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0f, 90f);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    public static StringFormat Typographic(StringAlignment alignment, StringAlignment lineAlignment)
    {
        var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = alignment,
            LineAlignment = lineAlignment,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
        };
        return format;
    }

    public static void DrawText(Graphics g, string text, Font font, Color color, RectangleF bounds, StringAlignment alignment)
    {
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using var format = Typographic(alignment, StringAlignment.Center);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, bounds, format);
    }
}

internal enum ButtonKind
{
    Primary,
    Secondary,
}

/// <summary>圆角按钮：主按钮是强调蓝底白字，次按钮白底细边；支持悬停/按下/禁用/焦点框和键盘触发。</summary>
internal sealed class RoundedButton : Control
{
    private const float PadX = 16f;
    private const float Radius = 8f;
    private ButtonKind _kind = ButtonKind.Secondary;
    private bool _hover;
    private bool _pressed;

    public RoundedButton()
    {
        SetStyle(
            ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor,
            true);
        Height = 34;
        Width = 72;
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ButtonKind Kind
    {
        get => _kind;
        set
        {
            _kind = value;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int MinWidth { get; set; } = 68;

    /// <summary>按钮圆角外露出的底色：窗口上默认是窗口底色，放在白卡片里时改成白色。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color SurfaceColor { get; set; } = TranslateUi.WindowColor;

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        UpdateWidth();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateWidth();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        _pressed = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            _pressed = true;
            Focus();
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_pressed)
        {
            _pressed = false;
            Invalidate();
        }
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Enabled && e.KeyCode is Keys.Enter or Keys.Space)
        {
            e.Handled = true;
            OnClick(EventArgs.Empty);
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(SurfaceColor);

        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using var path = TranslateDraw.RoundedRect(rect, Radius);
        Color fill;
        Color border;
        Color ink;
        if (_kind == ButtonKind.Primary)
        {
            fill = !Enabled ? Color.FromArgb(0xB8, 0xC6, 0xD9)
                : _pressed ? TranslateUi.AccentPressedColor
                : _hover ? TranslateUi.AccentHoverColor
                : TranslateUi.AccentColor;
            border = fill;
            ink = Color.White;
        }
        else
        {
            fill = !Enabled ? Color.FromArgb(0xF7, 0xF8, 0xFA)
                : _pressed ? Color.FromArgb(0xEA, 0xF0, 0xF7)
                : _hover ? Color.FromArgb(0xF5, 0xF8, 0xFC)
                : Color.White;
            border = !Enabled ? Color.FromArgb(0xE7, 0xEB, 0xF1) : TranslateUi.ControlBorderColor;
            ink = !Enabled ? TranslateUi.PlaceholderColor : TranslateUi.InkColor;
        }

        using (var fillBrush = new SolidBrush(fill))
        {
            g.FillPath(fillBrush, path);
        }

        if (_kind == ButtonKind.Secondary || Focused)
        {
            var borderColor = Focused ? TranslateUi.AccentColor : border;
            using var borderPen = new Pen(borderColor, Focused ? 1.5f : 1f);
            g.DrawPath(borderPen, path);
        }

        TranslateDraw.DrawText(g, Text, Font, ink, new RectangleF(0f, 0f, Width, Height), StringAlignment.Center);
    }

    private void UpdateWidth()
    {
        if (string.IsNullOrEmpty(Text) || Font is null)
        {
            return;
        }

        var measured = TextRenderer.MeasureText(
            Text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        var width = Math.Max(MinWidth, (int)Math.Ceiling(measured.Width + PadX * 2f));
        if (Width != width)
        {
            Width = width;
        }
    }
}

/// <summary>白底圆角卡片：底板和描边自己画，子控件放在内边距里面，圆角不会被盖住。</summary>
internal sealed class CardPanel : Panel
{
    private Color _borderColor = TranslateUi.CardBorderColor;

    public CardPanel()
    {
        SetStyle(
            ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw,
            true);
        BackColor = TranslateUi.WindowColor;
        Padding = new Padding(12, 8, 8, 8);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float Radius { get; set; } = 10f;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor
    {
        get => _borderColor;
        set
        {
            if (_borderColor != value)
            {
                _borderColor = value;
                Invalidate();
            }
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using var path = TranslateDraw.RoundedRect(rect, Radius);
        using var fill = new SolidBrush(Color.White);
        using var border = new Pen(_borderColor, 1f);
        g.FillPath(fill, path);
        g.DrawPath(border, path);
        base.OnPaint(e);
    }
}

/// <summary>窗口顶栏：强调色「译」徽标、标题/副标题、右上角关闭按钮；空白处按住可拖动整个无边框窗口。</summary>
internal sealed class HeaderBar : Control
{
    private readonly Font _titleFont;
    private readonly Font _smallFont;
    private readonly Font _badgeFont;
    private bool _closeHover;

    public HeaderBar(Font titleFont, Font smallFont, Font badgeFont)
    {
        _titleFont = titleFont;
        _smallFont = smallFont;
        _badgeFont = badgeFont;
        SetStyle(
            ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw,
            true);
        BackColor = TranslateUi.WindowColor;
        Dock = DockStyle.Fill;
    }

    public event EventHandler? CloseClicked;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var badge = new RectangleF(0f, (Height - 30f) / 2f, 30f, 30f);
        using (var badgePath = TranslateDraw.RoundedRect(badge, 8f))
        using (var badgeFill = new SolidBrush(TranslateUi.AccentColor))
        {
            g.FillPath(badgeFill, badgePath);
        }

        TranslateDraw.DrawText(g, "译", _badgeFont, Color.White, badge, StringAlignment.Center);

        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float titleHeight;
        float smallHeight;
        using (var format = TranslateDraw.Typographic(StringAlignment.Near, StringAlignment.Near))
        {
            titleHeight = g.MeasureString("翻译", _titleFont, new PointF(0, 0), format).Height;
            smallHeight = g.MeasureString("多引擎翻译", _smallFont, new PointF(0, 0), format).Height;
        }

        var top = (Height - (titleHeight + smallHeight + 1f)) / 2f;
        TranslateDraw.DrawText(g, "翻译", _titleFont, TranslateUi.InkColor, new RectangleF(42f, top, Width - 90f, titleHeight + 2f), StringAlignment.Near);
        TranslateDraw.DrawText(g, "多引擎翻译", _smallFont, TranslateUi.HintColor, new RectangleF(42f, top + titleHeight + 1f, Width - 90f, smallHeight + 2f), StringAlignment.Near);

        var close = CloseRect();
        if (_closeHover)
        {
            using var hoverPath = TranslateDraw.RoundedRect(new RectangleF(close.X, close.Y, close.Width, close.Height), 7f);
            using var hoverFill = new SolidBrush(Color.FromArgb(0xE7, 0xEC, 0xF3));
            g.FillPath(hoverFill, hoverPath);
        }

        var cx = close.X + close.Width / 2f;
        var cy = close.Y + close.Height / 2f;
        using var pen = new Pen(_closeHover ? TranslateUi.InkColor : Color.FromArgb(0x55, 0x60, 0x70), 1.6f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        g.DrawLine(pen, cx - 4.5f, cy - 4.5f, cx + 4.5f, cy + 4.5f);
        g.DrawLine(pen, cx + 4.5f, cy - 4.5f, cx - 4.5f, cy + 4.5f);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var over = CloseRect().Contains(e.Location);
        Cursor = over ? Cursors.Hand : Cursors.Default;
        if (over != _closeHover)
        {
            _closeHover = over;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_closeHover)
        {
            _closeHover = false;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        if (CloseRect().Contains(e.Location))
        {
            CloseClicked?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (FindForm() is { } form)
        {
            TranslateDraw.BeginWindowDrag(form.Handle);
        }
    }

    private Rectangle CloseRect() => new(Width - 32, (Height - 30) / 2, 30, 30);
}

internal sealed record LanguageChoice(string Text, string Code);

/// <summary>翻译语言选择器：圆角白底，点击弹出可滚动的自定义列表。</summary>
internal sealed class TargetPicker : Control
{
    private IReadOnlyList<LanguageChoice> _items = Array.Empty<LanguageChoice>();
    private int _selectedIndex = -1;
    private bool _hover;
    private bool _wasOpenOnDown;
    private long _popupClosedAt;
    private LanguagePopup? _popup;

    public TargetPicker()
    {
        SetStyle(
            ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = TranslateUi.WindowColor;
        Height = 34;
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.ComboBox;
        AccessibleName = "翻译语言";
    }

    public event EventHandler? SelectedIndexChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            var clamped = _items.Count == 0 ? -1 : Math.Clamp(value, 0, _items.Count - 1);
            if (clamped == _selectedIndex)
            {
                return;
            }

            _selectedIndex = clamped;
            Invalidate();
        }
    }

    public string SelectedCode => SelectedIndex >= 0 ? _items[SelectedIndex].Code : TranslateProtocol.AutoTarget;

    public void SetItems(IReadOnlyList<LanguageChoice> items, string selectedCode)
    {
        _items = items;
        var index = 0;
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Code == selectedCode)
            {
                index = i;
                break;
            }
        }

        _selectedIndex = items.Count == 0 ? -1 : index;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using var path = TranslateDraw.RoundedRect(rect, 8f);
        using (var fill = new SolidBrush(_hover ? Color.FromArgb(0xFA, 0xFB, 0xFD) : Color.White))
        {
            g.FillPath(fill, path);
        }

        using (var border = new Pen(Focused ? TranslateUi.AccentColor : TranslateUi.ControlBorderColor, Focused ? 1.5f : 1f))
        {
            g.DrawPath(border, path);
        }

        var text = SelectedIndex >= 0 ? _items[SelectedIndex].Text : "";
        TranslateDraw.DrawText(g, text, Font, TranslateUi.InkColor, new RectangleF(12f, 0f, Width - 38f, Height), StringAlignment.Near);

        var cx = Width - 17f;
        var cy = Height / 2f;
        using var chevron = new Pen(Color.FromArgb(0x55, 0x60, 0x70), 1.6f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        g.DrawLine(chevron, cx - 4f, cy - 2f, cx, cy + 2f);
        g.DrawLine(chevron, cx, cy + 2f, cx + 4f, cy - 2f);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            Focus();
            _wasOpenOnDown = _popup is { IsDisposed: false };
            if (_wasOpenOnDown)
            {
                _popup?.Close();
            }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && !_wasOpenOnDown && Environment.TickCount64 - _popupClosedAt >= 250 && ClientRectangle.Contains(e.Location))
        {
            OpenPopup();
        }
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Enter or Keys.Space or Keys.Down or Keys.Up || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space || (e.Alt && e.KeyCode == Keys.Down))
        {
            e.Handled = true;
            OpenPopup();
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
    }

    private void OpenPopup()
    {
        if (_popup is { IsDisposed: false } || _items.Count == 0 || Owner() is not { } owner)
        {
            return;
        }

        var popup = new LanguagePopup(_items, SelectedIndex, RectangleToScreen(ClientRectangle), Font, index =>
        {
            if (index == SelectedIndex)
            {
                return;
            }

            SelectedIndex = index;
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        });
        _popup = popup;
        popup.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_popup, popup))
            {
                _popup = null;
                _popupClosedAt = Environment.TickCount64;
            }

            if (IsHandleCreated && !IsDisposed && FindForm() is { Visible: true })
            {
                Focus();
            }
        };
        popup.Show(owner);
    }

    private Form? Owner() => FindForm();
}

/// <summary>语言下拉浮层：无边框圆角小窗，列表可滚动，点选或回车确定，Esc 或失去焦点关闭。</summary>
internal sealed class LanguagePopup : Form
{
    private const int ItemHeight = 32;
    private const int VisibleItems = 10;

    private readonly ListBox _list;
    private readonly Action<int> _picked;

    public LanguagePopup(IReadOnlyList<LanguageChoice> items, int selectedIndex, Rectangle anchorScreen, Font font, Action<int> picked)
    {
        _picked = picked;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        KeyPreview = true;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = TranslateUi.CardBorderColor;
        Padding = new Padding(1);

        var visible = Math.Min(items.Count, VisibleItems);
        var width = Math.Max(anchorScreen.Width, 260);
        var height = visible * ItemHeight + 2;
        ClientSize = new Size(width, height);

        var area = Screen.FromRectangle(anchorScreen).WorkingArea;
        var x = Math.Clamp(anchorScreen.Left, area.Left, Math.Max(area.Left, area.Right - width));
        var below = anchorScreen.Bottom + 4;
        var y = below + height <= area.Bottom ? below : Math.Max(area.Top, anchorScreen.Top - 4 - height);
        Location = new Point(x, y);

        _list = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = ItemHeight,
            IntegralHeight = false,
            Font = font,
            BackColor = Color.White,
            ForeColor = TranslateUi.InkColor,
            HorizontalScrollbar = false,
            TabStop = false,
        };
        foreach (var item in items)
        {
            _list.Items.Add(item);
        }

        if (items.Count > 0)
        {
            _list.SelectedIndex = Math.Clamp(selectedIndex, 0, items.Count - 1);
        }

        _list.DrawItem += (_, e) => OnDrawItem(e);
        _list.Click += (_, _) => Commit();
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                Commit();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        Controls.Add(_list);
        Shown += (_, _) =>
        {
            if (_list.SelectedIndex >= 0)
            {
                var top = Math.Clamp(_list.SelectedIndex - VisibleItems / 2, 0, Math.Max(0, items.Count - visible));
                _list.TopIndex = top;
            }

            _list.Focus();
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        TranslateDraw.TryRoundCorners(this);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Close();
    }

    private void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count)
        {
            return;
        }

        var choice = (LanguageChoice)_list.Items[e.Index]!;
        var selected = (e.State & DrawItemState.Selected) != 0;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var back = new SolidBrush(selected ? Color.FromArgb(0xEA, 0xF2, 0xFD) : Color.White))
        {
            g.FillRectangle(back, e.Bounds);
        }

        TranslateDraw.DrawText(
            g,
            choice.Text,
            _list.Font,
            selected ? TranslateUi.AccentColor : TranslateUi.InkColor,
            new RectangleF(e.Bounds.X + 14f, e.Bounds.Y, e.Bounds.Width - 34f, e.Bounds.Height),
            StringAlignment.Near);

        if (e.Index == _list.SelectedIndex)
        {
            var cx = e.Bounds.Right - 17f;
            var cy = e.Bounds.Y + e.Bounds.Height / 2f;
            using var check = new Pen(TranslateUi.AccentColor, 1.8f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
            };
            g.DrawLines(check, [new PointF(cx - 4f, cy), new PointF(cx - 1f, cy + 3.5f), new PointF(cx + 5f, cy - 3.5f)]);
        }
    }

    private void Commit()
    {
        var index = _list.SelectedIndex;
        Close();
        if (index >= 0)
        {
            _picked(index);
        }
    }
}
