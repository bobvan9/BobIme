using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace BobIme.Shell.Translate;

/// <summary>
/// 路线一的结果层：把框选的截图原样铺在框选区域上，每次截图翻译只画一个覆盖整个框选区域的文字块：
/// 等待阶段（构造时 `waiting: true`、空块表）不画原图，整个选区先填成采样背景色并在中央画旋转等待环；
/// 稍久的阶段会在环下方显示一行状态（已发送、等待响应；已响应、正在接收译文及已收到字数），
/// 很快被下一阶段顶替的转瞬状态不显示，字数更新限频，块太小放不下就不显示；
/// 译文回来后在同一窗口原地切换（先按整块只采样一次背景色和前景色盖掉原文，再以设置里的字号为最小字号（默认 10pt），
/// 按实际折行自动选能填满整个选区的最大整数字号（上不封顶）；缩到最小字号仍放不下才折行并显示这一块自己的滚动条）。
/// 结果态右上角有复制、关闭两个图标（点图标或点文字复制译文，点关闭/Esc/右键/点选区外关闭），顶部几行文字会避让图标；
/// 翻译过程中的错误直接以文字显示在方块里，不再弹另外的提示条。
/// 自己拿焦点（为了接 Esc / Ctrl+C），挂到钩子的临时放行名单上。
/// 传进来的框选位图默认归它所有、关掉时释放；等待阶段传 `ownsCrop: false` 由调度层暂管，切成译文时再 `TakeCropOwnership()`。
/// </summary>
internal sealed class TranslateOverlayForm : Form
{
    internal const int WaitingStatusDelayMs = 400;
    internal const int WaitingCountUpdateMs = 500;
    private const int CopyDoneMs = 1500;
    private const int ToastMs = 2200;
    private const int SpinnerIntervalMs = 30;
    private const int ErrorMinFontPt = 12;
    private const float WaitingStatusGap = 10f;
    private const float WaitingStatusMargin = 12f;
    private const float IconButtonSize = 28f;
    private const float IconGap = 6f;
    private const float IconMargin = 8f;
    private const float IconTextGap = 8f;
    private const float IconGlyphSize = 14f;
    private const float IconMaxWidthShare = 0.35f;
    private const int PillPadX = 12;
    private const int PillPadY = 6;
    private const int PillMargin = 10;
    private const int MinColorDelta = 90;
    private const int BackgroundTolerance = 40;
    private const int MaxBackgroundGapPx = 8;
    private const float ScrollbarWidth = 5f;
    private const float ScrollbarInset = 2f;
    private const float ScrollbarGap = 2f;
    private const float MinThumbHeight = 16f;
    private const float ScrollbarReserve = ScrollbarWidth + ScrollbarInset * 2f + ScrollbarGap;

    private static readonly Color ErrorPillFill = Color.FromArgb(0xF8, 0xFF, 0xF1, 0xF0);
    private static readonly Color ErrorPillBorder = Color.FromArgb(0x4D, 0xB4, 0x23, 0x18);
    private static readonly Color ErrorTextOnDark = Color.FromArgb(255, 255, 158, 150);
    private static readonly StringFormat Typographic = CreateTypographic();

    private readonly Bitmap _crop;
    private readonly List<TranslateBlock> _drawable;
    private readonly List<DrawnBlock> _drawn = new();
    private readonly Dictionary<TranslateBlock, float> _scrollOffsets = new();
    private readonly Dictionary<TranslateBlock, (Color Background, Color Foreground)> _styles = new();
    private readonly Dictionary<(bool Bold, float FontPx), Font> _fonts = new();
    private readonly int _overlayFontPt;
    private float _overlayFontPx;
    private float _dpiY = 96f;
    private int _fittedFontPt;
    private readonly Font _pillFont = TranslateUi.BodyFont();
    private readonly System.Windows.Forms.Timer _feedbackTimer = new() { Interval = ToastMs };
    private readonly System.Windows.Forms.Timer _spinnerTimer = new() { Interval = SpinnerIntervalMs };
    private readonly Stopwatch _spinnerClock = new();
    private Color _waitingBackground = Color.White;
    private Color _waitingForeground = Color.Black;
    private bool _waiting;
    private TranslateWaitPhase _waitPhase = TranslateWaitPhase.None;
    private long _waitPhaseSeenMs;
    private int _waitReceivedChars;
    private string? _waitService;
    private TranslateWaitPhase _shownWaitPhase = TranslateWaitPhase.None;
    private int _shownWaitChars;
    private long _shownWaitCountMs;
    private string? _waitingStatusText;
    private bool _ownsCrop;
    private bool _copyDone;
    private string? _copyError;
    private RectangleF _copyButton;
    private RectangleF _closeButton;
    private bool _hoverCopy;
    private bool _hoverClose;
    private string? _errorText;
    private float _errorFontPx;
    private IReadOnlyList<string> _errorLines = Array.Empty<string>();
    private float _errorLineHeight;
    private RectangleF _errorContent;
    private float _errorScroll;
    private float _errorMaxScroll;
    private Color _errorForeground = TranslateUi.ErrorColor;
    private bool _activated;
    private DrawnBlock? _dragBlock;
    private float _dragGrab;

    private readonly record struct IconMetrics(
        float Scale,
        float Margin,
        float Size,
        float Gap,
        RectangleF CopyRect,
        RectangleF CloseRect,
        float ReserveWidth,
        float ReserveBottom);

    private sealed class DrawnBlock
    {
        public DrawnBlock(
            TranslateBlock block,
            RectangleF cover,
            RectangleF box,
            Color background,
            Color foreground,
            Font font,
            IReadOnlyList<string> lines,
            float lineHeight,
            float textLeft,
            float textTop,
            float contentHeight,
            bool scrollable)
        {
            Block = block;
            Cover = cover;
            Box = box;
            Background = background;
            Foreground = foreground;
            Font = font;
            Lines = lines;
            LineHeight = lineHeight;
            TextLeft = textLeft;
            TextTop = textTop;
            ContentHeight = contentHeight;
            Scrollable = scrollable;
        }

        public TranslateBlock Block { get; }
        public RectangleF Cover { get; }
        public RectangleF Box { get; }
        public Color Background { get; }
        public Color Foreground { get; }
        public Font Font { get; }
        public IReadOnlyList<string> Lines { get; }
        public float LineHeight { get; }
        public float TextLeft { get; }
        public float TextTop { get; }
        public float ContentHeight { get; }
        public bool Scrollable { get; }
        public float ScrollOffset { get; set; }
        public RectangleF ScrollTrack { get; set; }
        public RectangleF ScrollThumb { get; set; }
        public float MaxScroll => Math.Max(0f, ContentHeight - Box.Height);
        public float TextStartY => Scrollable ? Box.Top - ScrollOffset : TextTop;
    }

    public TranslateOverlayForm(
        Bitmap crop,
        Rectangle screenBounds,
        IReadOnlyList<TranslateBlock> drawableBlocks,
        int fontPt = TranslateLayout.DefaultOverlayFontPt,
        bool waiting = false,
        bool ownsCrop = true)
    {
        _crop = crop;
        _ownsCrop = ownsCrop;
        _drawable = new List<TranslateBlock>(drawableBlocks);
        _overlayFontPt = TranslateLayout.ClampOverlayFontPt(fontPt);
        _fittedFontPt = _overlayFontPt;
        _waiting = waiting;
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
        if (waiting)
        {
            PrepareWaiting();
        }
        else
        {
            PrepareLayout();
        }

        _feedbackTimer.Tick += (_, _) =>
        {
            _feedbackTimer.Stop();
            _copyDone = false;
            _copyError = null;
            Invalidate();
        };
        _spinnerTimer.Tick += (_, _) =>
        {
            if (_waiting)
            {
                if (AdvanceWaitingStatus())
                {
                    Invalidate();
                }
                else
                {
                    Invalidate(SpinnerInvalidation());
                }
            }
        };
    }

    /// <summary>整选区单块实际用的字号（不小于构造时传入的最小字号，可放大到填满选区）。</summary>
    internal int FittedFontPt => _fittedFontPt;

    /// <summary>等待阶段结束、裁图所有权转交给结果层后由调度层调用。</summary>
    internal void TakeCropOwnership() => _ownsCrop = true;

    /// <summary>翻译过程中出错：停掉等待环，直接在这个方块内用文字显示错误（不再另弹提示条）。</summary>
    internal void ShowError(string message)
    {
        _waiting = false;
        _spinnerTimer.Stop();
        _spinnerClock.Stop();
        _errorText = string.IsNullOrWhiteSpace(message) ? "翻译失败" : message;
        _copyDone = false;
        _copyError = null;
        _feedbackTimer.Stop();
        _hoverCopy = false;
        _hoverClose = false;
        _waitingStatusText = null;
        _drawable.Clear();
        _drawn.Clear();
        PrepareErrorLayout();
        Invalidate();
    }

    /// <summary>
    /// 等待阶段的进度（后台线程经调度层转回界面线程）：只记录，等这个阶段持续够久才显示；
    /// 一闪而过的阶段（还没显示就被下一阶段或结果顶掉）不显示；接收中的字数也隔一会儿才更新一次。
    /// </summary>
    internal void SetWaitingProgress(TranslateWaitProgress progress)
    {
        if (!_waiting || progress.Phase == TranslateWaitPhase.None)
        {
            return;
        }

        if (progress.Phase == TranslateWaitPhase.Receiving)
        {
            _waitReceivedChars = Math.Max(_waitReceivedChars, progress.ReceivedChars);
        }

        if (progress.Service is not null)
        {
            _waitService = progress.Service;
        }

        if (progress.Phase > _waitPhase)
        {
            _waitPhase = progress.Phase;
            _waitPhaseSeenMs = _spinnerClock.ElapsedMilliseconds;
        }
    }

    internal static string? WaitingStatusText(TranslateWaitPhase phase, int receivedChars, string service = "豆包") => phase switch
    {
        TranslateWaitPhase.Recognizing => "正在本机识别文字…",
        TranslateWaitPhase.WaitingResponse => $"已发送，等待{service}响应…",
        TranslateWaitPhase.Receiving when receivedChars > 0 => $"{service}已响应，正在接收译文（已收到 {receivedChars} 字）…",
        TranslateWaitPhase.Receiving => $"{service}已响应，正在接收译文…",
        _ => null,
    };

    private bool AdvanceWaitingStatus()
    {
        if (!_waiting)
        {
            return false;
        }

        var now = _spinnerClock.ElapsedMilliseconds;
        if (_waitPhase != TranslateWaitPhase.None
            && _waitPhase != _shownWaitPhase
            && now - _waitPhaseSeenMs >= WaitingStatusDelayMs)
        {
            _shownWaitPhase = _waitPhase;
            _shownWaitChars = _shownWaitPhase == TranslateWaitPhase.Receiving ? _waitReceivedChars : 0;
            _shownWaitCountMs = now;
            _waitingStatusText = WaitingStatusText(_shownWaitPhase, _shownWaitChars, _waitService ?? "豆包");
            return true;
        }

        if (_shownWaitPhase == TranslateWaitPhase.Receiving
            && _waitPhase == TranslateWaitPhase.Receiving
            && _waitReceivedChars != _shownWaitChars
            && now - _shownWaitCountMs >= WaitingCountUpdateMs)
        {
            _shownWaitChars = _waitReceivedChars;
            _shownWaitCountMs = now;
            _waitingStatusText = WaitingStatusText(_shownWaitPhase, _shownWaitChars, _waitService ?? "豆包");
            return true;
        }

        return false;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_waiting)
        {
            _spinnerTimer.Start();
        }

        WindowFocus.Force(this);
    }

    protected override void OnActivated(EventArgs e)
    {
        _activated = true;
        base.OnActivated(e);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (_activated && !IsDisposed)
        {
            Close();
        }
    }

    /// <summary>更新文字块：新增块只排版自己并复算受影响的旧块，重排块表时才整表重建（已滚动的块保留滚动位置）。</summary>
    public void UpdateDrawable(IReadOnlyList<TranslateBlock> drawableBlocks)
    {
        if (_waiting && drawableBlocks.Count > 0)
        {
            _waiting = false;
            _spinnerTimer.Stop();
            _spinnerClock.Stop();
            _waitingStatusText = null;
        }

        var common = 0;
        while (common < _drawable.Count
            && common < drawableBlocks.Count
            && Equals(_drawable[common], drawableBlocks[common]))
        {
            common++;
        }

        if (common == _drawable.Count)
        {
            if (common == drawableBlocks.Count)
            {
                return;
            }

            for (var i = common; i < drawableBlocks.Count; i++)
            {
                _drawable.Add(drawableBlocks[i]);
            }

            AppendLayout(common);
            Invalidate();
            return;
        }

        foreach (var drawn in _drawn)
        {
            if (drawn.Scrollable)
            {
                _scrollOffsets[ScrollKey(drawn.Block)] = drawn.ScrollOffset;
            }
        }

        _drawable.Clear();
        _drawable.AddRange(drawableBlocks);
        PrepareLayout();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        if (_waiting)
        {
            DrawWaiting(g);
            return;
        }

        if (_errorText is not null)
        {
            DrawError(g);
            return;
        }

        g.DrawImageUnscaled(_crop, 0, 0);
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
                var y = block.TextStartY;
                foreach (var line in block.Lines)
                {
                    g.DrawString(line, block.Font, ink, block.TextLeft, y, Typographic);
                    y += block.LineHeight;
                }
            }

            g.Restore(state);
            if (block.Scrollable)
            {
                DrawScrollbar(g, block);
            }
        }

        DrawIcons(g);
        DrawFeedback(g);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right)
        {
            Close();
            return;
        }

        if (e.Button != MouseButtons.Left || _waiting)
        {
            return;
        }

        var icons = IconsFor(ClientSize.Width, ClientSize.Height);
        _copyButton = icons.CopyRect;
        _closeButton = icons.CloseRect;
        if (icons.CloseRect.Contains(e.Location))
        {
            Close();
            return;
        }

        if (_errorText is not null)
        {
            return;
        }

        if (icons.CopyRect.Contains(e.Location))
        {
            CopyAll();
            return;
        }

        if (TryBeginScrollbarDrag(e.Location))
        {
            return;
        }

        if (HitBlock(e.Location) is { } hit)
        {
            CopyBlock(hit.Block);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragBlock is not null)
        {
            MoveThumbTo(_dragBlock, e.Y - _dragGrab);
            return;
        }

        var icons = IconsFor(ClientSize.Width, ClientSize.Height);
        _copyButton = icons.CopyRect;
        _closeButton = icons.CloseRect;
        var canUseIcons = !_waiting;
        var copyOver = canUseIcons && _errorText is null && icons.CopyRect.Contains(e.Location);
        var closeOver = canUseIcons && icons.CloseRect.Contains(e.Location);
        if (copyOver != _hoverCopy || closeOver != _hoverClose)
        {
            _hoverCopy = copyOver;
            _hoverClose = closeOver;
            InvalidateIcons(icons);
        }

        bool over;
        if (!canUseIcons)
        {
            over = false;
        }
        else if (copyOver || closeOver)
        {
            over = true;
        }
        else
        {
            over = _errorText is null && HitBlock(e.Location) is not null;
        }

        var wanted = over ? Cursors.Hand : Cursors.Default;
        if (Cursor != wanted)
        {
            Cursor = wanted;
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_hoverCopy && !_hoverClose)
        {
            return;
        }

        _hoverCopy = false;
        _hoverClose = false;
        InvalidateIcons(IconsFor(ClientSize.Width, ClientSize.Height));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _dragBlock is not null)
        {
            _dragBlock = null;
            Capture = false;
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture)
        {
            _dragBlock = null;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_errorText is not null)
        {
            if (_errorMaxScroll <= 0.01f)
            {
                return;
            }

            var wheelLines = SystemInformation.MouseWheelScrollLines;
            var wheelStep = wheelLines > 0 ? wheelLines * _errorLineHeight : _errorContent.Height;
            var target = Math.Clamp(_errorScroll - e.Delta / 120f * wheelStep, 0f, _errorMaxScroll);
            if (Math.Abs(target - _errorScroll) > 0.01f)
            {
                _errorScroll = target;
                Invalidate();
            }

            return;
        }

        var block = ScrollBlockAt(e.Location);
        if (block is null)
        {
            return;
        }

        var lines = SystemInformation.MouseWheelScrollLines;
        var step = lines > 0 ? lines * block.LineHeight : block.Box.Height;
        var notches = e.Delta / 120f;
        SetScrollOffset(block, block.ScrollOffset - notches * step);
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
            if (!_waiting && _errorText is null)
            {
                CopyAll();
            }

            return;
        }

        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _feedbackTimer.Dispose();
            _spinnerTimer.Dispose();
            if (_ownsCrop)
            {
                _crop.Dispose();
            }

            _pillFont.Dispose();
            foreach (var font in _fonts.Values)
            {
                font.Dispose();
            }

            _fonts.Clear();
        }

        base.Dispose(disposing);
    }

    private void PrepareWaiting()
    {
        using var screen = Graphics.FromHwnd(IntPtr.Zero);
        UpdateFontSizes(screen.DpiY);
        var imageBounds = new RectangleF(0, 0, _crop.Width, _crop.Height);
        var baseline = new TranslateBlock(0, 0, 1000, 1000, "", "", null, 0f, false, null);
        (_waitingBackground, _waitingForeground) = StyleFor(baseline, imageBounds);
        _spinnerClock.Start();
    }

    private void DrawWaiting(Graphics g)
    {
        AdvanceWaitingStatus();
        using (var background = new SolidBrush(_waitingBackground))
        {
            g.FillRectangle(background, ClientRectangle);
        }

        var bounds = new RectangleF(0, 0, ClientSize.Width, ClientSize.Height);
        var scale = _dpiY / 96f;
        var angle = (float)(_spinnerClock.Elapsed.TotalSeconds * 360.0 % 360.0);
        DrawWaitingSpinner(g, bounds, _waitingForeground, scale, angle);
        DrawWaitingStatus(g, bounds, scale);
    }

    private void DrawWaitingStatus(Graphics g, RectangleF bounds, float scale)
    {
        var text = _waitingStatusText;
        if (string.IsNullOrEmpty(text) || bounds.Width <= 0f || bounds.Height <= 0f)
        {
            return;
        }

        var diameter = WaitingSpinnerDiameter(bounds.Width, bounds.Height, scale);
        if (diameter <= 0f)
        {
            return;
        }

        var lineHeight = _pillFont.GetHeight(g);
        var top = bounds.Y + (bounds.Height + diameter) / 2f + WaitingStatusGap * scale;
        if (top + lineHeight > bounds.Bottom - 4f * scale)
        {
            return;
        }

        var maxWidth = Math.Max(1f, bounds.Width - WaitingStatusMargin * 2f * scale);
        var fitted = FitWaitingStatusText(g, text, maxWidth);
        if (fitted.Length == 0)
        {
            return;
        }

        var measured = g.MeasureString(fitted, _pillFont, new PointF(0, 0), Typographic);
        var left = bounds.X + (bounds.Width - measured.Width) / 2f;
        using var ink = new SolidBrush(Color.FromArgb(220, _waitingForeground));
        g.DrawString(fitted, _pillFont, ink, left, top, Typographic);
    }

    private string FitWaitingStatusText(Graphics g, string text, float maxWidth)
    {
        if (MeasureWaitingStatusWidth(g, text) <= maxWidth)
        {
            return text;
        }

        const string ellipsis = "…";
        if (MeasureWaitingStatusWidth(g, ellipsis) > maxWidth)
        {
            return "";
        }

        var body = text.TrimEnd('…');
        for (var length = body.Length - 1; length > 0; length--)
        {
            var candidate = body[..length].TrimEnd() + ellipsis;
            if (MeasureWaitingStatusWidth(g, candidate) <= maxWidth)
            {
                return candidate;
            }
        }

        return ellipsis;
    }

    private float MeasureWaitingStatusWidth(Graphics g, string text) =>
        g.MeasureString(text, _pillFont, new PointF(0, 0), Typographic).Width;

    private static void DrawWaitingSpinner(Graphics g, RectangleF bounds, Color foreground, float scale, float angleDegrees)
    {
        var diameter = WaitingSpinnerDiameter(bounds.Width, bounds.Height, scale);
        if (diameter <= 0f)
        {
            return;
        }

        var stroke = Math.Min(Math.Max(2f * scale, diameter * 0.1f), Math.Max(1f, diameter - 1f));
        var ring = new RectangleF(
            bounds.X + (bounds.Width - diameter) / 2f + stroke / 2f,
            bounds.Y + (bounds.Height - diameter) / 2f + stroke / 2f,
            Math.Max(1f, diameter - stroke),
            Math.Max(1f, diameter - stroke));
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var track = new Pen(Color.FromArgb(42, foreground), stroke))
        {
            g.DrawEllipse(track, ring);
        }

        using (var arc = new Pen(Color.FromArgb(235, foreground), stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        })
        {
            g.DrawArc(arc, ring, angleDegrees, 250f);
        }

        g.SmoothingMode = smoothing;
    }

    private static float WaitingSpinnerDiameter(float width, float height, float scale)
    {
        var shortest = Math.Min(width, height);
        if (shortest <= 0f)
        {
            return 0f;
        }

        var diameter = Math.Clamp(shortest * 0.35f, 12f * scale, 40f * scale);
        return Math.Min(diameter, Math.Max(4f * scale, shortest - 4f * scale));
    }

    private Rectangle SpinnerInvalidation()
    {
        var diameter = WaitingSpinnerDiameter(ClientSize.Width, ClientSize.Height, _dpiY / 96f);
        var extent = (int)MathF.Ceiling(diameter + 8f);
        return new Rectangle(
            (ClientSize.Width - extent) / 2,
            (ClientSize.Height - extent) / 2,
            extent,
            extent);
    }

    private void PrepareErrorLayout()
    {
        using var g = Graphics.FromHwnd(IntPtr.Zero);
        UpdateFontSizes(g.DpiY);
        _errorForeground = ErrorColorFor(_waitingBackground);
        var width = Math.Max(1, ClientSize.Width);
        var height = Math.Max(1, ClientSize.Height);
        var scale = _dpiY / 96f;
        var icons = IconsFor(width, height);
        var pad = Math.Min(16f * scale, Math.Min(width, height) * 0.15f);
        var contentRight = Math.Min(
            width - pad,
            Math.Max(pad + width * 0.45f, icons.CloseRect.X - 4f * icons.Scale));
        var content = new RectangleF(
            pad,
            pad,
            Math.Max(1f, contentRight - pad),
            Math.Max(1f, height - pad * 2f));
        var text = _errorText ?? "";
        // 错误提示不跟着译文放大填满整块：以 max(最小字号, 12pt) 为上限，放得下就用它，放不下再往下缩到 6pt。
        var maxPt = Math.Clamp(
            Math.Max(_overlayFontPt, ErrorMinFontPt),
            TranslateLayout.MinOverlayFontPt,
            TranslateLayout.MaxOverlayFontPt);
        var fitPt = TranslateLayout.FitOverlayFontPt(TranslateLayout.MinOverlayFontPt, pt =>
        {
            if (pt > maxPt)
            {
                return true;
            }

            var px = TranslateLayout.OverlayFontPx(pt, _dpiY);
            var measure = MeasureFor(g, FontFor(false, px));
            return TranslateLayout.WrapAtFont(text, content.Width, px, content.Height, measure).Overflows;
        });
        _errorFontPx = TranslateLayout.OverlayFontPx(fitPt, _dpiY);
        var font = FontFor(false, _errorFontPx);
        var wrapped = TranslateLayout.WrapAtFont(text, content.Width, _errorFontPx, content.Height, MeasureFor(g, font));
        _errorLines = wrapped.Lines;
        _errorLineHeight = wrapped.LineHeight;
        _errorContent = content;
        _errorScroll = 0f;
        _errorMaxScroll = Math.Max(0f, wrapped.ContentHeight - content.Height);
    }

    private void DrawError(Graphics g)
    {
        using (var background = new SolidBrush(_waitingBackground))
        {
            g.FillRectangle(background, ClientRectangle);
        }

        if (_errorLines.Count > 0)
        {
            var font = FontFor(false, _errorFontPx);
            var state = g.Save();
            g.SetClip(_errorContent, CombineMode.Intersect);
            using (var ink = new SolidBrush(_errorForeground))
            {
                var y = _errorContent.Top - _errorScroll;
                foreach (var line in _errorLines)
                {
                    g.DrawString(line, font, ink, _errorContent.Left, y, Typographic);
                    y += _errorLineHeight;
                }
            }

            g.Restore(state);
        }

        DrawIcons(g);
    }

    private static Color ErrorColorFor(Color background) =>
        TranslateLayout.ContrastColor(background) == Color.Black ? TranslateUi.ErrorColor : ErrorTextOnDark;

    private IconMetrics IconsFor(float width, float height)
    {
        var scale = Math.Max(0.5f, _dpiY / 96f);
        var margin = IconMargin * scale;
        var gap = IconGap * scale;
        var size = IconButtonSize * scale;
        var textGap = IconTextGap * scale;
        var neededWidth = 2f * size + gap + margin + textGap;
        var neededHeight = size + margin * 2f;
        var fit = Math.Min(1f, Math.Min(width / Math.Max(1f, neededWidth), height / Math.Max(1f, neededHeight)));
        var share = width * IconMaxWidthShare;
        if (share > 0f && neededWidth * fit > share)
        {
            fit = Math.Min(fit, share / neededWidth);
        }

        fit = Math.Max(0.25f, fit);
        margin *= fit;
        gap *= fit;
        size *= fit;
        textGap *= fit;
        scale *= fit;
        var closeX = width - margin - size;
        var copyX = closeX - gap - size;
        return new IconMetrics(
            scale,
            margin,
            size,
            gap,
            new RectangleF(copyX, margin, size, size),
            new RectangleF(closeX, margin, size, size),
            2f * size + gap + margin + textGap,
            margin + size + textGap);
    }

    private Func<int, float>? IconAvoidingWidths(RectangleF box, float baseWidth, float fontPx, Func<string, float, SizeF> measure)
    {
        var icons = IconsFor(box.Width, box.Height);
        var avoid = Math.Min(icons.ReserveWidth, baseWidth * 0.45f);
        if (baseWidth - avoid < 2f * fontPx)
        {
            return null;
        }

        var lineHeight = Math.Max(1f, measure("国Ag", fontPx).Height);
        var iconLines = Math.Max(1, (int)MathF.Ceiling(icons.ReserveBottom / lineHeight));
        var narrowWidth = Math.Max(1f, baseWidth - avoid);
        return line => line < iconLines ? narrowWidth : baseWidth;
    }

    private Color IconForeground() =>
        !_waiting && _errorText is null && _drawn.Count > 0 ? _drawn[0].Foreground : _waitingForeground;

    private void DrawIcons(Graphics g)
    {
        var icons = IconsFor(ClientSize.Width, ClientSize.Height);
        _copyButton = icons.CopyRect;
        _closeButton = icons.CloseRect;
        var foreground = IconForeground();
        if (_errorText is null)
        {
            DrawIconButton(g, icons.CopyRect, foreground, _hoverCopy);
            var glyph = GlyphRect(icons.CopyRect, icons.Scale);
            if (_copyDone)
            {
                DrawCheckGlyph(g, glyph, foreground, icons.Scale);
            }
            else
            {
                DrawCopyGlyph(g, glyph, foreground, icons.Scale);
            }
        }

        DrawIconButton(g, icons.CloseRect, foreground, _hoverClose);
        DrawCloseGlyph(g, GlyphRect(icons.CloseRect, icons.Scale), foreground, icons.Scale);
    }

    private static RectangleF GlyphRect(RectangleF button, float scale)
    {
        var size = Math.Min(IconGlyphSize * scale, Math.Min(button.Width, button.Height) * 0.52f);
        return new RectangleF(
            button.X + (button.Width - size) / 2f,
            button.Y + (button.Height - size) / 2f,
            size,
            size);
    }

    private static void DrawIconButton(Graphics g, RectangleF rect, Color foreground, bool hover)
    {
        if (rect.Width <= 0f || rect.Height <= 0f)
        {
            return;
        }

        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = RoundedRect(rect, rect.Width * 0.28f))
        {
            using (var fill = new SolidBrush(Color.FromArgb(hover ? 58 : 26, foreground)))
            {
                g.FillPath(fill, path);
            }

            using (var border = new Pen(Color.FromArgb(hover ? 64 : 36, foreground), 1f))
            {
                g.DrawPath(border, path);
            }
        }

        g.SmoothingMode = smoothing;
    }

    private static void DrawCopyGlyph(Graphics g, RectangleF glyph, Color foreground, float scale)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(Color.FromArgb(235, foreground), Math.Max(1.2f, 1.8f * scale))
        {
            LineJoin = LineJoin.Round,
        })
        using (var back = RoundedRect(
            new RectangleF(glyph.X, glyph.Y, glyph.Width * 0.62f, glyph.Height * 0.62f),
            glyph.Width * 0.12f))
        using (var front = RoundedRect(
            new RectangleF(
                glyph.X + glyph.Width * 0.34f,
                glyph.Y + glyph.Height * 0.34f,
                glyph.Width * 0.62f,
                glyph.Height * 0.62f),
            glyph.Width * 0.12f))
        {
            g.DrawPath(pen, back);
            g.DrawPath(pen, front);
        }

        g.SmoothingMode = smoothing;
    }

    private static void DrawCloseGlyph(Graphics g, RectangleF glyph, Color foreground, float scale)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(Color.FromArgb(235, foreground), Math.Max(1.2f, 1.9f * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        })
        {
            var left = glyph.X + glyph.Width * 0.16f;
            var right = glyph.Right - glyph.Width * 0.16f;
            var top = glyph.Y + glyph.Height * 0.16f;
            var bottom = glyph.Bottom - glyph.Height * 0.16f;
            g.DrawLine(pen, left, top, right, bottom);
            g.DrawLine(pen, right, top, left, bottom);
        }

        g.SmoothingMode = smoothing;
    }

    private static void DrawCheckGlyph(Graphics g, RectangleF glyph, Color foreground, float scale)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(Color.FromArgb(235, foreground), Math.Max(1.4f, 2.1f * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        })
        {
            var points = new[]
            {
                new PointF(glyph.X + glyph.Width * 0.12f, glyph.Y + glyph.Height * 0.52f),
                new PointF(glyph.X + glyph.Width * 0.40f, glyph.Y + glyph.Height * 0.80f),
                new PointF(glyph.Right - glyph.Width * 0.08f, glyph.Y + glyph.Height * 0.20f),
            };
            g.DrawLines(pen, points);
        }

        g.SmoothingMode = smoothing;
    }

    private void InvalidateIcons(IconMetrics icons)
    {
        var union = RectangleF.Union(icons.CopyRect, icons.CloseRect);
        var rect = Rectangle.Ceiling(union);
        rect.Inflate(3, 3);
        Invalidate(rect);
    }

    private void DrawFeedback(Graphics g)
    {
        if (_copyError is null)
        {
            return;
        }

        var measured = MeasurePill(g, _copyError);
        var pillWidth = Math.Min(Math.Max(1, ClientSize.Width - 16), measured.Width + PillPadX * 2);
        var pillHeight = measured.Height + PillPadY * 2;
        var x = Math.Max(8, (ClientSize.Width - pillWidth) / 2);
        var y = Math.Max(8, ClientSize.Height - pillHeight - PillMargin);
        DrawErrorChip(g, new Rectangle(x, y, pillWidth, pillHeight), _copyError);
    }

    private void DrawErrorChip(Graphics g, Rectangle pill, string text)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = RoundedRect(pill, 8))
        {
            using (var background = new SolidBrush(ErrorPillFill))
            {
                g.FillPath(background, path);
            }

            using (var border = new Pen(ErrorPillBorder, 1f))
            {
                g.DrawPath(border, path);
            }
        }

        g.SmoothingMode = smoothing;
        using var ink = new SolidBrush(TranslateUi.ErrorColor);
        var state = g.Save();
        g.SetClip(new Rectangle(pill.X + PillPadX, pill.Y, Math.Max(1, pill.Width - PillPadX * 2), pill.Height));
        var textTop = pill.Y + (pill.Height - _pillFont.GetHeight(g)) / 2f;
        g.DrawString(text, _pillFont, ink, pill.X + PillPadX, textTop, Typographic);
        g.Restore(state);
    }

    private void PrepareLayout()
    {
        using var g = Graphics.FromImage(_crop);
        using var screen = Graphics.FromHwnd(IntPtr.Zero);
        UpdateFontSizes(screen.DpiY);
        _fittedFontPt = _overlayFontPt;
        var imageBounds = new RectangleF(0, 0, _crop.Width, _crop.Height);
        var blocks = BlockRects(_drawable);
        _drawn.Clear();
        for (var i = 0; i < blocks.Count; i++)
        {
            if (LayoutBlock(i, blocks, imageBounds, g, preservedScroll: null) is { } drawn)
            {
                _drawn.Add(drawn);
            }
        }
    }

    private void UpdateFontSizes(float dpiY)
    {
        _dpiY = dpiY;
        _overlayFontPx = TranslateLayout.OverlayFontPx(_overlayFontPt, dpiY);
    }

    private void AppendLayout(int firstAdded)
    {
        using var g = Graphics.FromImage(_crop);
        using var screen = Graphics.FromHwnd(IntPtr.Zero);
        UpdateFontSizes(screen.DpiY);
        var imageBounds = new RectangleF(0, 0, _crop.Width, _crop.Height);
        var blocks = BlockRects(_drawable);
        var existingCount = _drawn.Count;
        var addedRects = new List<RectangleF>(blocks.Count - firstAdded);
        for (var i = firstAdded; i < blocks.Count; i++)
        {
            var rect = blocks[i].Rect;
            if (rect.Width < 2f || rect.Height < 2f)
            {
                continue;
            }

            addedRects.Add(rect);
            if (LayoutBlock(i, blocks, imageBounds, g, preservedScroll: null) is { } drawn)
            {
                _drawn.Add(drawn);
            }
        }

        if (addedRects.Count == 0)
        {
            return;
        }

        for (var j = 0; j < existingCount; j++)
        {
            var drawn = _drawn[j];
            if (!NeedsRelayout(drawn, addedRects, imageBounds))
            {
                continue;
            }

            var index = IndexOfBlock(blocks, drawn.Block);
            if (index < 0)
            {
                continue;
            }

            if (LayoutBlock(index, blocks, imageBounds, g, drawn.Scrollable ? drawn.ScrollOffset : null) is { } updated)
            {
                _drawn[j] = updated;
            }
        }
    }

    private List<(TranslateBlock Block, RectangleF Rect)> BlockRects(IReadOnlyList<TranslateBlock> drawableBlocks)
    {
        var imageBounds = new RectangleF(0, 0, _crop.Width, _crop.Height);
        var blocks = new List<(TranslateBlock Block, RectangleF Rect)>(drawableBlocks.Count);
        foreach (var block in drawableBlocks)
        {
            blocks.Add((block, RectangleF.Intersect(block.ToPixelRect(_crop.Size), imageBounds)));
        }

        return blocks;
    }

    private bool NeedsRelayout(DrawnBlock drawn, List<RectangleF> addedRects, RectangleF imageBounds)
    {
        var original = RectangleF.Intersect(drawn.Block.ToPixelRect(_crop.Size), imageBounds);
        if (drawn.Box.Width <= original.Width + 0.01f)
        {
            return false;
        }

        foreach (var rect in addedRects)
        {
            if (rect.Top < original.Bottom
                && rect.Bottom > original.Top
                && rect.Left - TranslateLayout.CoverInflate < drawn.Box.Right - 0.01f)
            {
                return true;
            }
        }

        return false;
    }

    private static int IndexOfBlock(List<(TranslateBlock Block, RectangleF Rect)> blocks, TranslateBlock block)
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            if (ReferenceEquals(blocks[i].Block, block))
            {
                return i;
            }
        }

        for (var i = 0; i < blocks.Count; i++)
        {
            if (Equals(blocks[i].Block, block))
            {
                return i;
            }
        }

        return -1;
    }

    private DrawnBlock? LayoutBlock(
        int index,
        List<(TranslateBlock Block, RectangleF Rect)> blocks,
        RectangleF imageBounds,
        Graphics g,
        float? preservedScroll)
    {
        var (block, rect) = blocks[index];
        if (rect.Width < 2f || rect.Height < 2f)
        {
            return null;
        }

        var (background, foreground) = StyleFor(block, rect);
        // 整选区唯一一块以设定字号为最小字号，用实际折行选能填满整个选区的最大整数磅值（上不封顶）；通用多块路径仍用设定字号。
        var fillsSelection = rect.Width >= imageBounds.Width - 0.01f && rect.Height >= imageBounds.Height - 0.01f;
        var fontPx = _overlayFontPx;
        Func<int, float>? widths = null;
        if (fillsSelection)
        {
            _fittedFontPt = FitSelectionFontPt(block, rect, g);
            fontPx = TranslateLayout.OverlayFontPx(_fittedFontPt, _dpiY);
            widths = IconAvoidingWidths(rect, rect.Width, fontPx, MeasureFor(g, FontFor(block.Bold, fontPx)));
        }

        var fitted = FitAtFont(index, rect, blocks, imageBounds, block.Translation, block.Bold, fontPx, background, g, widths);
        var box = fitted.Box;
        var wrapped = fitted.Wrapped;
        var font = FontFor(block.Bold, fontPx);
        var scrollable = wrapped.Overflows && wrapped.Lines.Count > 1;
        if (scrollable)
        {
            var baseWidth = Math.Max(1f, box.Width - ScrollbarReserve);
            var scrollWidths = fillsSelection ? IconAvoidingWidths(box, baseWidth, fontPx, MeasureFor(g, font)) : null;
            wrapped = TranslateLayout.WrapAtFont(block.Translation, baseWidth, fontPx, box.Height, MeasureFor(g, font), scrollWidths);
        }

        var cover = RectangleF.Intersect(RectangleF.Inflate(box, TranslateLayout.CoverInflate, TranslateLayout.CoverInflate), imageBounds);
        // 整次框选只有一块，译文从区块左上角开始排；普通小块仍在框内垂直居中。
        var fillsImage = box.Width >= imageBounds.Width - 0.01f && box.Height >= imageBounds.Height - 0.01f;
        var textTop = box.Top + (fillsImage ? 0f : Math.Max(0f, (box.Height - wrapped.ContentHeight) / 2f));
        var drawn = new DrawnBlock(
            block, cover, box, background, foreground, font, wrapped.Lines, wrapped.LineHeight, box.Left, textTop, wrapped.ContentHeight, scrollable);
        if (scrollable)
        {
            if (preservedScroll is float saved)
            {
                drawn.ScrollOffset = Math.Clamp(saved, 0f, drawn.MaxScroll);
            }
            else if (_scrollOffsets.TryGetValue(ScrollKey(block), out var remembered))
            {
                drawn.ScrollOffset = Math.Clamp(remembered, 0f, drawn.MaxScroll);
            }
        }

        UpdateScrollbar(drawn);
        return drawn;
    }

    private int FitSelectionFontPt(TranslateBlock block, RectangleF box, Graphics g)
    {
        return TranslateLayout.FitOverlayFontPt(_overlayFontPt, pt =>
        {
            var fontPx = TranslateLayout.OverlayFontPx(pt, _dpiY);
            var measure = MeasureFor(g, FontFor(block.Bold, fontPx));
            var widths = IconAvoidingWidths(box, box.Width, fontPx, measure);
            return TranslateLayout.WrapAtFont(block.Translation, box.Width, fontPx, box.Height, measure, widths).Overflows;
        });
    }

    private (RectangleF Box, TranslateLayout.WrappedText Wrapped) FitAtFont(
        int index,
        RectangleF rect,
        List<(TranslateBlock Block, RectangleF Rect)> blocks,
        RectangleF imageBounds,
        string text,
        bool bold,
        float fontPx,
        Color background,
        Graphics g,
        Func<int, float>? widthForLines = null)
    {
        var measure = MeasureFor(g, FontFor(bold, fontPx));
        var box = rect;
        var wrapped = TranslateLayout.WrapAtFont(text, box.Width, fontPx, box.Height, measure, widthForLines);
        if (box.Height < wrapped.LineHeight)
        {
            box = TranslateLayout.GrowToMinHeight(box, wrapped.LineHeight, imageBounds);
            wrapped = TranslateLayout.WrapAtFont(text, box.Width, fontPx, box.Height, measure, widthForLines);
        }

        if (wrapped.Overflows
            && TryWidenToFitAtFont(index, box, blocks, imageBounds, text, fontPx, background, measure) is RectangleF widened)
        {
            box = widened;
            wrapped = TranslateLayout.WrapAtFont(text, box.Width, fontPx, box.Height, measure, widthForLines);
        }

        return (box, wrapped);
    }

    private (Color Background, Color Foreground) StyleFor(TranslateBlock block, RectangleF rect)
    {
        // 同一区块重排（译文变化）时沿用首次整块采样的背景/前景。
        var key = StyleKey(block);
        if (_styles.TryGetValue(key, out var style))
        {
            return style;
        }

        var background = TranslateLayout.SampleBackground(_crop, Rectangle.Round(rect)) ?? block.BackgroundColor ?? Color.White;
        var foreground = block.TextColor is Color guessed && ColorDelta(guessed, background) >= MinColorDelta
            ? guessed
            : TranslateLayout.ContrastColor(background);
        style = (background, foreground);
        _styles[key] = style;
        return style;
    }

    private static TranslateBlock StyleKey(TranslateBlock block) => block with { Translation = "" };

    private static TranslateBlock ScrollKey(TranslateBlock block) => block with { Translation = "" };

    private RectangleF? TryWidenToFitAtFont(
        int index,
        RectangleF rect,
        List<(TranslateBlock Block, RectangleF Rect)> blocks,
        RectangleF imageBounds,
        string text,
        float fontPx,
        Color background,
        Func<string, float, SizeF> measure)
    {
        var maxRight = MaxRightEdge(index, rect, blocks, imageBounds);
        var maxWidth = Math.Max(rect.Width, maxRight - rect.Left);
        if (TranslateLayout.WidthToFitAtFont(text, rect, maxWidth, fontPx, measure) is not float wantedWidth)
        {
            return null;
        }

        var scanStart = (int)MathF.Ceiling(rect.Right + TranslateLayout.CoverInflate);
        var scanEnd = Math.Min(_crop.Width, (int)MathF.Ceiling(rect.Left + wantedWidth + TranslateLayout.CoverInflate));
        var scanTop = Math.Max(0, (int)MathF.Floor(rect.Top - TranslateLayout.CoverInflate));
        var scanBottom = Math.Min(_crop.Height, (int)MathF.Ceiling(rect.Bottom + TranslateLayout.CoverInflate));
        var stop = FreeRightEdge(scanStart, scanEnd, scanTop, scanBottom, background);
        var freeRight = Math.Max(rect.Right, stop - TranslateLayout.CoverInflate);
        var freeMaxWidth = Math.Max(rect.Width, freeRight - rect.Left);
        return TranslateLayout.WidthToFitAtFont(text, rect, freeMaxWidth, fontPx, measure) is float fitWidth
            ? new RectangleF(rect.X, rect.Y, fitWidth, rect.Height)
            : null;
    }

    private static void UpdateScrollbar(DrawnBlock block)
    {
        if (!block.Scrollable)
        {
            block.ScrollTrack = RectangleF.Empty;
            block.ScrollThumb = RectangleF.Empty;
            return;
        }

        var track = new RectangleF(
            block.Box.Right - ScrollbarInset - ScrollbarWidth,
            block.Box.Top + ScrollbarInset,
            ScrollbarWidth,
            Math.Max(1f, block.Box.Height - ScrollbarInset * 2f));
        var thumbHeight = Math.Min(track.Height, Math.Max(MinThumbHeight, track.Height * block.Box.Height / block.ContentHeight));
        var travel = Math.Max(0f, track.Height - thumbHeight);
        var ratio = block.MaxScroll > 0.01f ? block.ScrollOffset / block.MaxScroll : 0f;
        block.ScrollTrack = track;
        block.ScrollThumb = new RectangleF(track.X, track.Top + travel * Math.Clamp(ratio, 0f, 1f), track.Width, thumbHeight);
    }

    private static void DrawScrollbar(Graphics g, DrawnBlock block)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var trackPath = RoundedBar(block.ScrollTrack))
        using (var trackBrush = new SolidBrush(Color.FromArgb(28, block.Foreground)))
        {
            g.FillPath(trackBrush, trackPath);
        }

        using (var thumbPath = RoundedBar(block.ScrollThumb))
        using (var thumbBrush = new SolidBrush(Color.FromArgb(150, block.Foreground)))
        {
            g.FillPath(thumbBrush, thumbPath);
        }

        g.SmoothingMode = smoothing;
    }

    private DrawnBlock? ScrollBlockAt(Point point)
    {
        for (var i = _drawn.Count - 1; i >= 0; i--)
        {
            var block = _drawn[i];
            if (!block.Box.Contains(point.X, point.Y))
            {
                continue;
            }

            return block.Scrollable ? block : null;
        }

        return null;
    }

    private bool TryBeginScrollbarDrag(Point point)
    {
        for (var i = _drawn.Count - 1; i >= 0; i--)
        {
            var block = _drawn[i];
            if (!block.Box.Contains(point.X, point.Y))
            {
                continue;
            }

            if (!block.Scrollable || !RectangleF.Inflate(block.ScrollTrack, 3f, 0f).Contains(point.X, point.Y))
            {
                return false;
            }

            if (block.ScrollThumb.Contains(point.X, point.Y))
            {
                _dragGrab = point.Y - block.ScrollThumb.Y;
            }
            else
            {
                _dragGrab = block.ScrollThumb.Height / 2f;
                MoveThumbTo(block, point.Y - _dragGrab);
            }

            _dragBlock = block;
            Capture = true;
            return true;
        }

        return false;
    }

    private void MoveThumbTo(DrawnBlock block, float thumbTop)
    {
        var travel = block.ScrollTrack.Height - block.ScrollThumb.Height;
        if (travel <= 0.01f)
        {
            return;
        }

        var clamped = Math.Clamp(thumbTop, block.ScrollTrack.Top, block.ScrollTrack.Bottom - block.ScrollThumb.Height);
        var offset = (clamped - block.ScrollTrack.Top) / travel * block.MaxScroll;
        SetScrollOffset(block, offset);
    }

    private void SetScrollOffset(DrawnBlock block, float offset)
    {
        var clamped = Math.Clamp(offset, 0f, block.MaxScroll);
        if (Math.Abs(clamped - block.ScrollOffset) < 0.01f)
        {
            return;
        }

        block.ScrollOffset = clamped;
        UpdateScrollbar(block);
        Invalidate();
    }

    private static Func<string, float, SizeF> MeasureFor(Graphics g, Font font) => (text, _) => MeasureLine(g, text, font);

    private float MaxRightEdge(int index, RectangleF rect, List<(TranslateBlock Block, RectangleF Rect)> blocks, RectangleF imageBounds)
    {
        var right = imageBounds.Right;
        for (var i = 0; i < blocks.Count; i++)
        {
            if (i == index)
            {
                continue;
            }

            var other = blocks[i].Rect;
            if (other.Width < 2f || other.Height < 2f)
            {
                continue;
            }

            if (other.Top < rect.Bottom && other.Bottom > rect.Top)
            {
                right = Math.Min(right, other.Left - TranslateLayout.CoverInflate);
            }
        }

        return right;
    }

    private int FreeRightEdge(int startX, int endX, int top, int bottom, Color background)
    {
        var gap = 0;
        for (var x = Math.Max(0, startX); x < Math.Min(_crop.Width, endX); x++)
        {
            if (ColumnIsBackground(x, top, bottom, background))
            {
                gap = 0;
                continue;
            }

            gap++;
            if (gap > MaxBackgroundGapPx)
            {
                return x - gap + 1;
            }
        }

        return endX;
    }

    private bool ColumnIsBackground(int x, int top, int bottom, Color background)
    {
        for (var y = top; y < bottom; y++)
        {
            var c = _crop.GetPixel(x, y);
            if (Math.Abs(c.R - background.R) > BackgroundTolerance
                || Math.Abs(c.G - background.G) > BackgroundTolerance
                || Math.Abs(c.B - background.B) > BackgroundTolerance)
            {
                return false;
            }
        }

        return true;
    }

    private DrawnBlock? HitBlock(Point point)
    {
        for (var i = _drawn.Count - 1; i >= 0; i--)
        {
            if (_drawn[i].Box.Contains(point.X, point.Y))
            {
                return _drawn[i];
            }
        }

        return null;
    }

    private static SizeF MeasureLine(Graphics g, string text, Font font)
    {
        var measured = g.MeasureString(text, font, new PointF(0, 0), Typographic);
        return new SizeF(measured.Width, font.GetHeight(g));
    }

    private Font FontFor(bool bold, float fontPx)
    {
        if (!_fonts.TryGetValue((bold, fontPx), out var font))
        {
            font = new Font("Microsoft YaHei UI", fontPx, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            _fonts[(bold, fontPx)] = font;
        }

        return font;
    }

    private Size MeasurePill(Graphics g, string text)
    {
        var measured = g.MeasureString(text, _pillFont, new PointF(0, 0), Typographic);
        return new Size((int)MathF.Ceiling(measured.Width), (int)MathF.Ceiling(_pillFont.GetHeight(g)));
    }

    private void CopyBlock(TranslateBlock block)
    {
        if (string.IsNullOrEmpty(block.Translation))
        {
            return;
        }

        try
        {
            Clipboard.SetText(block.Translation);
            FlashCopyDone();
        }
        catch (ExternalException)
        {
            ShowCopyError();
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
            FlashCopyDone();
        }
        catch (ExternalException)
        {
            ShowCopyError();
        }
    }

    private void FlashCopyDone()
    {
        _copyError = null;
        _copyDone = true;
        _feedbackTimer.Stop();
        _feedbackTimer.Interval = CopyDoneMs;
        _feedbackTimer.Start();
        Invalidate();
    }

    private void ShowCopyError()
    {
        _copyDone = false;
        _copyError = "复制失败：剪贴板被别的程序占用了";
        _feedbackTimer.Stop();
        _feedbackTimer.Interval = ToastMs;
        _feedbackTimer.Start();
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

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius) =>
        RoundedRect(new RectangleF(bounds.X, bounds.Y, bounds.Width, bounds.Height), radius);

    private static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        var r = Math.Max(0f, Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2f));
        var d = r * 2f;
        var path = new GraphicsPath();
        if (d <= 0.01f)
        {
            path.AddRectangle(bounds);
            return path;
        }

        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath RoundedBar(RectangleF bounds)
    {
        var radius = Math.Min(bounds.Width, bounds.Height) / 2f;
        var d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
