using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace BobIme.Shell.Translate;

/// <summary>
/// 路线一的结果层：把框选的截图原样铺在框选区域上，每次截图翻译只画一个覆盖整个框选区域的文字块：
/// 先按整块只采样一次背景色和前景色盖掉原文，再以设置里的字号为上限（默认 10pt），按实际折行自动选能整块放下的
/// 最大整数字号（最小 6pt）画全部译文；到 6pt 仍放不下才折行并显示这一块自己的滚动条。
/// 点文字复制整块译文，Ctrl+C 或右上角「复制全部」复制全部译文，Esc、右键或点击覆盖层外任何地方关闭。
/// 自己拿焦点（为了接 Esc / Ctrl+C），挂到钩子的临时放行名单上。
/// 传进来的框选位图归它所有，关掉时释放。
/// </summary>
internal sealed class TranslateOverlayForm : Form
{
    private const string HintText = "点击复制译文　Esc / 右键关闭";
    private const string HintTextShort = "点击复制译文　Esc 关闭";
    private const string CopyAllText = "复制全部";
    private const int ToastMs = 1800;
    private const int PillPadX = 12;
    private const int PillPadY = 6;
    private const int PillTop = 10;
    private const int NarrowWidth = 560;
    private const int MinColorDelta = 90;
    private const int BackgroundTolerance = 40;
    private const int MaxBackgroundGapPx = 8;
    private const float ScrollbarWidth = 5f;
    private const float ScrollbarInset = 2f;
    private const float ScrollbarGap = 2f;
    private const float MinThumbHeight = 16f;
    private const float ScrollbarReserve = ScrollbarWidth + ScrollbarInset * 2f + ScrollbarGap;

    private static readonly Color PillFill = Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF);
    private static readonly Color PillBorder = Color.FromArgb(0x26, 0x1F, 0x1F, 0x1F);
    private static readonly Color PillShadow = Color.FromArgb(0x1A, 0x00, 0x00, 0x00);
    private static readonly Color ErrorPillFill = Color.FromArgb(0xF8, 0xFF, 0xF1, 0xF0);
    private static readonly Color ErrorPillBorder = Color.FromArgb(0x4D, 0xB4, 0x23, 0x18);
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
    private readonly System.Windows.Forms.Timer _toastTimer = new() { Interval = ToastMs };
    private string? _toast;
    private bool _toastError;
    private Rectangle _hintPill;
    private string _hintPillText = "";
    private bool _hintPillError;
    private Rectangle _copyAllRect;
    private bool _copyAllVisible;
    private bool _activated;
    private DrawnBlock? _dragBlock;
    private float _dragGrab;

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
        int fontPt = TranslateLayout.DefaultOverlayFontPt)
    {
        _crop = crop;
        _drawable = new List<TranslateBlock>(drawableBlocks);
        _overlayFontPt = TranslateLayout.ClampOverlayFontPt(fontPt);
        _fittedFontPt = _overlayFontPt;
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

    /// <summary>整选区单块实际用的字号（不超过构造时传入的设定字号）。</summary>
    internal int FittedFontPt => _fittedFontPt;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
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

        var over = (_copyAllVisible && _copyAllRect.Contains(e.Location))
            || HitBlock(e.Location) is not null;
        var wanted = over ? Cursors.Hand : Cursors.Default;
        if (Cursor != wanted)
        {
            Cursor = wanted;
        }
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
        // 整选区唯一一块以设定字号为上限，用实际折行选能放下的最大整数磅值（最小 6pt）；通用多块路径仍用设定字号。
        var fillsSelection = rect.Width >= imageBounds.Width - 0.01f && rect.Height >= imageBounds.Height - 0.01f;
        var fontPx = _overlayFontPx;
        if (fillsSelection)
        {
            _fittedFontPt = FitSelectionFontPt(block, rect, g);
            fontPx = TranslateLayout.OverlayFontPx(_fittedFontPt, _dpiY);
        }

        var fitted = FitAtFont(index, rect, blocks, imageBounds, block.Translation, block.Bold, fontPx, background, g);
        var box = fitted.Box;
        var wrapped = fitted.Wrapped;
        var font = FontFor(block.Bold, fontPx);
        var scrollable = wrapped.Overflows && wrapped.Lines.Count > 1;
        if (scrollable)
        {
            wrapped = TranslateLayout.WrapAtFont(block.Translation, Math.Max(1f, box.Width - ScrollbarReserve), fontPx, box.Height, MeasureFor(g, font));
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
            return TranslateLayout.WrapAtFont(block.Translation, box.Width, fontPx, box.Height, measure).Overflows;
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
        Graphics g)
    {
        var measure = MeasureFor(g, FontFor(bold, fontPx));
        var box = rect;
        var wrapped = TranslateLayout.WrapAtFont(text, box.Width, fontPx, box.Height, measure);
        if (box.Height < wrapped.LineHeight)
        {
            box = TranslateLayout.GrowToMinHeight(box, wrapped.LineHeight, imageBounds);
            wrapped = TranslateLayout.WrapAtFont(text, box.Width, fontPx, box.Height, measure);
        }

        if (wrapped.Overflows
            && TryWidenToFitAtFont(index, box, blocks, imageBounds, text, fontPx, background, measure) is RectangleF widened)
        {
            box = widened;
            wrapped = TranslateLayout.WrapAtFont(text, box.Width, fontPx, box.Height, measure);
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

    private void DrawPills(Graphics g)
    {
        LayoutPills(g);
        DrawPill(g, _hintPill, _hintPillText, _hintPillError);
        if (_copyAllVisible)
        {
            DrawPill(g, _copyAllRect, CopyAllText, error: false);
        }
    }

    private void LayoutPills(Graphics g)
    {
        var hint = _toast ?? (ClientSize.Width >= NarrowWidth ? HintText : HintTextShort);
        var hintSize = MeasurePill(g, hint);
        var hintWidth = hintSize.Width + PillPadX * 2;
        var hintHeight = hintSize.Height + PillPadY * 2;
        var hintX = Math.Max(8, (ClientSize.Width - hintWidth) / 2);
        _hintPillText = hint;
        _hintPillError = _toastError && _toast is not null;

        var allSize = MeasurePill(g, CopyAllText);
        var allWidth = allSize.Width + PillPadX * 2;
        var allHeight = allSize.Height + PillPadY * 2;
        var allX = Math.Max(8, ClientSize.Width - allWidth - PillPadX);
        _copyAllVisible = ClientSize.Width >= NarrowWidth && allX >= hintX + hintWidth + PillPadX;

        var hintTop = new Rectangle(hintX, PillTop, hintWidth, hintHeight);
        var hintBottom = new Rectangle(hintX, Math.Max(PillTop, ClientSize.Height - hintHeight - PillTop), hintWidth, hintHeight);
        var allTop = new Rectangle(allX, PillTop, allWidth, allHeight);
        var allBottom = new Rectangle(allX, Math.Max(PillTop, ClientSize.Height - allHeight - PillTop), allWidth, allHeight);
        var topOverlap = OverlapArea(hintTop) + (_copyAllVisible ? OverlapArea(allTop) : 0);
        var bottomOverlap = OverlapArea(hintBottom) + (_copyAllVisible ? OverlapArea(allBottom) : 0);
        // 单块铺满选区时上、下重叠面积打平：提示落底，别压住从左上角开始的第一行译文。
        if (bottomOverlap <= topOverlap)
        {
            _hintPill = hintBottom;
            _copyAllRect = allBottom;
        }
        else
        {
            _hintPill = hintTop;
            _copyAllRect = allTop;
        }
    }

    private double OverlapArea(Rectangle pill)
    {
        var area = 0.0;
        var rect = new RectangleF(pill.X, pill.Y, pill.Width, pill.Height);
        foreach (var block in _drawn)
        {
            var overlap = RectangleF.Intersect(rect, block.Box);
            if (overlap.Width > 0 && overlap.Height > 0)
            {
                area += overlap.Width * overlap.Height;
            }
        }

        return area;
    }

    private Size MeasurePill(Graphics g, string text)
    {
        var measured = g.MeasureString(text, _pillFont, new PointF(0, 0), Typographic);
        return new Size((int)MathF.Ceiling(measured.Width), (int)MathF.Ceiling(_pillFont.GetHeight(g)));
    }

    private void DrawPill(Graphics g, Rectangle pill, string text, bool error)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var shadowPath = RoundedRect(new Rectangle(pill.X, pill.Y + 2, pill.Width, pill.Height), 8))
        using (var shadow = new SolidBrush(PillShadow))
        {
            g.FillPath(shadow, shadowPath);
        }

        using (var path = RoundedRect(pill, 8))
        {
            using (var background = new SolidBrush(error ? ErrorPillFill : PillFill))
            {
                g.FillPath(background, path);
            }

            using (var border = new Pen(error ? ErrorPillBorder : PillBorder, 1f))
            {
                g.DrawPath(border, path);
            }
        }

        g.SmoothingMode = smoothing;
        using var ink = new SolidBrush(error ? TranslateUi.ErrorColor : TranslateUi.InkColor);
        var textTop = pill.Y + (pill.Height - _pillFont.GetHeight(g)) / 2f;
        g.DrawString(text, _pillFont, ink, pill.X + PillPadX, textTop, Typographic);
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
