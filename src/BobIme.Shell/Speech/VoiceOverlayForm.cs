using System.Drawing.Drawing2D;
using BobIme.Shell.Interop;

namespace BobIme.Shell.Speech;

/// <summary>
/// 语音输入的浮层：不抢焦点、不进任务栏，摆在当前屏幕中线略偏下。
/// 录音时红点加一排随音量起伏的竖条，边说边出时竖条下面显示正在说的文字，
/// 识别时蓝点加缓慢起伏的竖条，出错时显示原因，几秒后自己收起。
/// </summary>
internal sealed class VoiceOverlayForm : FloatingForm
{
    private const int PadX = 16;
    private const int PadY = 10;
    private const int DotSize = 8;
    private const int DotGap = 10;
    private const int HintGap = 14;
    private const int WaveGap = 10;
    private const int TextGap = 6;
    private const int BarCount = 15;
    private const int BarWidth = 7;
    private const int BarGap = 6;
    private const int BarMaxHeight = 52;
    private const int BarMinHeight = 7;
    private const int MaxTextWidth = 520;
    private const int MinWidth = 120;
    private const int NoticeMilliseconds = 4500;
    private const int WaveInterval = 33;

    /// <summary>浮层纵向摆在工作区这个比例处：屏幕中线略偏下，不挡正在打的正文，也不像贴底那样容易看漏。</summary>
    private const float VerticalAnchor = 0.64f;

    private static readonly Color PanelColor = Color.FromArgb(0xF9, 0xF9, 0xF9);
    private static readonly Color InkColor = Color.FromArgb(0x1F, 0x1F, 0x1F);
    private static readonly Color HintColor = Color.FromArgb(0x6E, 0x76, 0x81);
    private static readonly Color BorderColor = Color.FromArgb(0xC8, 0xCC, 0xD0);
    private static readonly Color AccentColor = Color.FromArgb(0x0F, 0x6C, 0xBD);
    private static readonly Color ListeningColor = Color.FromArgb(0xD9, 0x2D, 0x2D);
    private static readonly Color ErrorColor = Color.FromArgb(0xB4, 0x23, 0x18);
    private static readonly Size MeasureSize = new(4000, 4000);

    private readonly Font _statusFont = new("Microsoft YaHei UI", 9.75f);
    private readonly Font _textFont = new("Microsoft YaHei UI", 12f);
    private readonly System.Windows.Forms.Timer _noticeTimer = new() { Interval = NoticeMilliseconds };
    private readonly System.Windows.Forms.Timer _waveTimer = new() { Interval = WaveInterval };
    private readonly float[] _bars = new float[BarCount];

    private string _status = "";
    private string _hint = "";
    private string _text = "";
    private bool _showDot;
    private bool _showWave;
    private bool _listening;
    private bool _notice;
    private Color _accent = ListeningColor;
    private float _level;
    private float _levelTarget;
    private float _phase;
    private int _headHeight;
    private Rectangle _dotRect;
    private Rectangle _statusRect;
    private Rectangle _hintRect;
    private Rectangle _waveRect;
    private Rectangle _textRect;

    public VoiceOverlayForm()
    {
        DoubleBuffered = true;
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            if (_notice)
            {
                HideOverlay();
            }
        };
        _waveTimer.Tick += (_, _) => AdvanceWave();
    }

    public void ShowListening(string hint, string text = "") =>
        ShowState("正在听…", hint, text, ListeningColor, showDot: true, showWave: true, listening: true, notice: false);

    public void ShowWorking(string text) =>
        ShowState("正在识别…", "", text, AccentColor, showDot: true, showWave: true, listening: false, notice: false);

    public void ShowNotice(string message) =>
        ShowState(message, "", "", ErrorColor, showDot: false, showWave: false, listening: false, notice: true);

    /// <summary>录音中上报的音量（0–1）：只记目标值，竖条在动画里平滑追过去。</summary>
    public void SetLevel(float level)
    {
        if (_listening && !_notice)
        {
            _levelTarget = Math.Clamp(level, 0f, 1f);
        }
    }

    /// <summary>边说边出：只换正文，状态行、竖条和提示原样。</summary>
    public void SetText(string text)
    {
        if (_notice || _text == text)
        {
            return;
        }

        _text = text;
        LayoutAndPaint();
    }

    public void HideOverlay()
    {
        _noticeTimer.Stop();
        _waveTimer.Stop();
        _notice = false;
        _showWave = false;
        _listening = false;
        _level = 0;
        _levelTarget = 0;
        _status = "";
        _hint = "";
        _text = "";
        if (Visible)
        {
            Hide();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(PanelColor);
        using (var border = new Pen(BorderColor))
        {
            g.DrawRectangle(border, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        if (_showDot)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(_accent);
            g.FillEllipse(brush, _dotRect);
            g.SmoothingMode = SmoothingMode.Default;
        }

        var topFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding
            | TextFormatFlags.NoPrefix | TextFormatFlags.Left;
        if (_status.Length > 0)
        {
            TextRenderer.DrawText(g, _status, _statusFont, _statusRect, _notice ? ErrorColor : InkColor, topFlags);
        }

        if (_hint.Length > 0)
        {
            TextRenderer.DrawText(g, _hint, _statusFont, _hintRect, HintColor, topFlags);
        }

        if (_showWave)
        {
            DrawWave(g);
        }

        if (_text.Length > 0)
        {
            TextRenderer.DrawText(g, _text, _textFont, _textRect, InkColor,
                TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.Left);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _noticeTimer.Dispose();
            _waveTimer.Dispose();
            _statusFont.Dispose();
            _textFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private void DrawWave(Graphics g)
    {
        var total = BarCount * BarWidth + (BarCount - 1) * BarGap;
        var left = _waveRect.Left + (_waveRect.Width - total) / 2f;
        var centerY = _waveRect.Top + _waveRect.Height / 2f;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(_accent);
        for (var i = 0; i < BarCount; i++)
        {
            var height = BarMinHeight + (BarMaxHeight - BarMinHeight) * _bars[i];
            var x = left + i * (BarWidth + BarGap);
            FillBar(g, brush, x, centerY - height / 2f, BarWidth, height);
        }

        g.SmoothingMode = SmoothingMode.Default;
    }

    // 两头圆的小竖条：圆角半径取宽高里较小的那一半，最矮时就是一颗圆点。
    private static void FillBar(Graphics g, Brush brush, float x, float y, float width, float height)
    {
        var r = Math.Min(width, height) / 2f;
        using var path = new GraphicsPath();
        path.AddArc(x, y, r * 2, r * 2, 180, 90);
        path.AddArc(x + width - r * 2, y, r * 2, r * 2, 270, 90);
        path.AddArc(x + width - r * 2, y + height - r * 2, r * 2, r * 2, 0, 90);
        path.AddArc(x, y + height - r * 2, r * 2, r * 2, 90, 90);
        path.CloseFigure();
        g.FillPath(brush, path);
    }

    private void AdvanceWave()
    {
        if (!_showWave)
        {
            _waveTimer.Stop();
            return;
        }

        _phase += 0.45f;
        _level += (_levelTarget - _level) * (_levelTarget > _level ? 0.5f : 0.22f);
        var center = (BarCount - 1) / 2f;
        for (var i = 0; i < BarCount; i++)
        {
            var t = Math.Abs(i - center) / center; // 0 中间 → 1 两端
            var weight = 1f - 0.62f * MathF.Pow(t, 1.5f); // 中间最高，两端约四成
            float target;
            if (_listening)
            {
                // 每根条错开相位：整排此起彼伏像电平表，而不是齐刷刷地一起伸缩；没声音时留一点轻微的呼吸。
                var shimmer = 0.72f + 0.28f * MathF.Sin(_phase * 0.85f + i * 1.25f);
                var breath = 0.05f * (0.5f + 0.5f * MathF.Sin(_phase * 0.4f + i * 0.7f));
                target = weight * (_level * shimmer + breath);
            }
            else
            {
                // 识别中：一道慢慢走过的波，安静地说还在等结果。
                var travel = 0.5f + 0.5f * MathF.Sin(_phase * 0.35f - i * 0.55f);
                target = weight * (0.10f + 0.34f * travel);
            }

            _bars[i] = Math.Clamp(target, 0f, 1f);
        }

        if (!_waveRect.IsEmpty)
        {
            Invalidate(_waveRect);
        }
    }

    private void ShowState(string status, string hint, string text, Color accent, bool showDot, bool showWave, bool listening, bool notice)
    {
        _status = status;
        _hint = hint;
        _text = text;
        _accent = accent;
        _showDot = showDot;
        _showWave = showWave;
        _listening = listening && showWave;
        _notice = notice;
        _noticeTimer.Stop();
        if (notice)
        {
            _noticeTimer.Start();
        }

        Array.Clear(_bars);
        _level = 0;
        _levelTarget = 0;
        _phase = 0;

        LayoutAndPaint();
        if (showWave)
        {
            if (!_waveTimer.Enabled)
            {
                _waveTimer.Start();
            }
        }
        else
        {
            _waveTimer.Stop();
        }

        if (!Visible)
        {
            Show();
        }

        // Show 出来那一刻窗口管理器可能按旧的定位放一次，摆完再压一回。
        Place();
    }

    private void LayoutAndPaint()
    {
        var topFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        var statusSize = TextRenderer.MeasureText(_status.Length > 0 ? _status : " ", _statusFont, MeasureSize, topFlags);
        var hintSize = _hint.Length > 0 ? TextRenderer.MeasureText(_hint, _statusFont, MeasureSize, topFlags) : Size.Empty;
        var dotRoom = _showDot ? DotSize + DotGap : 0;
        var topWidth = dotRoom + statusSize.Width + (hintSize.Width > 0 ? HintGap + hintSize.Width : 0);
        var topHeight = Math.Max(DotSize, statusSize.Height);

        var textFlags = TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        var textBoxWidth = 0;
        var textHeight = 0;
        if (_text.Length > 0)
        {
            // 先量不折行有多宽：放得下就按实际宽度收窄，放不下就固定按 MaxTextWidth 折行再画，
            // 量的时候和画的时候用同一个宽度，换行位置才对得上。
            var oneLine = TextRenderer.MeasureText(_text, _textFont, MeasureSize, topFlags);
            if (oneLine.Width <= MaxTextWidth)
            {
                textBoxWidth = oneLine.Width + 2;
                textHeight = oneLine.Height;
            }
            else
            {
                textBoxWidth = MaxTextWidth;
                textHeight = TextRenderer.MeasureText(_text, _textFont, new Size(MaxTextWidth, 0), textFlags).Height;
            }
        }

        var waveWidth = BarCount * BarWidth + (BarCount - 1) * BarGap;
        var waveRoom = _showWave ? WaveGap + BarMaxHeight : 0;
        var contentWidth = Math.Max(MinWidth, Math.Max(topWidth, textBoxWidth));
        if (_showWave)
        {
            contentWidth = Math.Max(contentWidth, waveWidth);
        }

        var height = PadY + topHeight + waveRoom + (textBoxWidth > 0 ? TextGap + textHeight : 0) + PadY;
        ClientSize = new Size(contentWidth + PadX * 2, height);
        // 正文多一行时只往下长：状态行和竖条钉在原处，不跟着整块上下挪。
        _headHeight = PadY + topHeight + waveRoom + PadY;

        var y = PadY;
        _dotRect = new Rectangle(PadX, y + (topHeight - DotSize) / 2, DotSize, DotSize);
        _statusRect = new Rectangle(PadX + dotRoom, y, statusSize.Width, topHeight);
        _hintRect = new Rectangle(_statusRect.Right + HintGap, y, hintSize.Width, topHeight);
        y += topHeight;
        _waveRect = Rectangle.Empty;
        if (_showWave)
        {
            y += WaveGap;
            _waveRect = new Rectangle(PadX, y, contentWidth, BarMaxHeight);
            y += BarMaxHeight;
        }

        _textRect = new Rectangle(PadX, y + TextGap, Math.Max(textBoxWidth, contentWidth), textHeight);

        Place();
        Invalidate();
    }

    private void Place()
    {
        var screen = Screen.FromHandle(Native.GetForegroundWindow());
        var area = screen.WorkingArea;
        var x = area.Left + (area.Width - Width) / 2;
        var anchorY = area.Top + (int)(area.Height * VerticalAnchor);
        var y = Math.Clamp(anchorY - _headHeight / 2, area.Top, Math.Max(area.Top, area.Bottom - Height));
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }
}
