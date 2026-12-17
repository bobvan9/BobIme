using System.Drawing.Drawing2D;
using BobIme.Shell.Interop;

namespace BobIme.Shell.Speech;

/// <summary>
/// 语音输入的浮层：不抢焦点、不进任务栏，贴在当前屏幕工作区底部正中。
/// 录音时显示红点和提示，边说边出时显示正在说的文字，出错时显示原因，几秒后自己收起。
/// </summary>
internal sealed class VoiceOverlayForm : FloatingForm
{
    private const int PadX = 16;
    private const int PadY = 10;
    private const int DotSize = 8;
    private const int DotGap = 10;
    private const int HintGap = 14;
    private const int TextGap = 6;
    private const int MaxTextWidth = 520;
    private const int BottomGap = 56;
    private const int MinWidth = 120;
    private const int NoticeMilliseconds = 4500;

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

    private string _status = "";
    private string _hint = "";
    private string _text = "";
    private bool _showDot;
    private bool _notice;
    private Color _accent = ListeningColor;
    private Rectangle _dotRect;
    private Rectangle _statusRect;
    private Rectangle _hintRect;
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
    }

    public void ShowListening(string hint, string text = "") =>
        ShowState("正在听…", hint, text, ListeningColor, showDot: true, notice: false);

    public void ShowWorking(string text) =>
        ShowState("正在识别…", "", text, AccentColor, showDot: true, notice: false);

    public void ShowNotice(string message) =>
        ShowState(message, "", "", ErrorColor, showDot: false, notice: true);

    /// <summary>边说边出：只换正文，状态行和提示原样。</summary>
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
        _notice = false;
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
            _statusFont.Dispose();
            _textFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private void ShowState(string status, string hint, string text, Color accent, bool showDot, bool notice)
    {
        _status = status;
        _hint = hint;
        _text = text;
        _accent = accent;
        _showDot = showDot;
        _notice = notice;
        _noticeTimer.Stop();
        if (notice)
        {
            _noticeTimer.Start();
        }

        LayoutAndPaint();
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

        var contentWidth = Math.Max(MinWidth, Math.Max(topWidth, textBoxWidth));
        var height = PadY + topHeight + (textBoxWidth > 0 ? TextGap + textHeight : 0) + PadY;
        ClientSize = new Size(contentWidth + PadX * 2, height);

        var y = PadY;
        _dotRect = new Rectangle(PadX, y + (topHeight - DotSize) / 2, DotSize, DotSize);
        _statusRect = new Rectangle(PadX + dotRoom, y, statusSize.Width, topHeight);
        _hintRect = new Rectangle(_statusRect.Right + HintGap, y, hintSize.Width, topHeight);
        _textRect = new Rectangle(PadX, y + topHeight + TextGap, Math.Max(textBoxWidth, contentWidth), textHeight);

        Place();
        Invalidate();
    }

    private void Place()
    {
        var screen = Screen.FromHandle(Native.GetForegroundWindow());
        var area = screen.WorkingArea;
        var x = area.Left + (area.Width - Width) / 2;
        var y = Math.Max(area.Top, area.Bottom - Height - BottomGap);
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }
}
