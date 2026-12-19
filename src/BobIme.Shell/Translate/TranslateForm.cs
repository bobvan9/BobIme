using System.Text;

namespace BobIme.Shell.Translate;

/// <summary>
/// 翻译窗口：无边框圆角卡片式界面，顶栏选译成什么语言，中间输入或粘贴文字，下面显示译文，可一键复制。
/// 这个窗口不整窗放行：还要用输入法在这里打字；Ctrl+Enter 翻译，Esc 关闭。
/// </summary>
internal sealed class TranslateForm : Form
{
    private const string CopyLabel = "复制译文";
    private const int ResizeBorder = 7;
    private const int WmNcHitTest = 0x0084;
    private const int HtClient = 1;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;

    private readonly Font _bodyFont = TranslateUi.BodyFont();
    private readonly Font _boldFont = TranslateUi.BoldFont();
    private readonly Font _contentFont = TranslateUi.ContentFont();
    private readonly Font _titleFont = TranslateUi.TitleFont();
    private readonly Font _smallFont = TranslateUi.SmallFont();
    private readonly Font _badgeFont = TranslateUi.BadgeFont();
    private readonly Func<string, string, IProgress<string>?, CancellationToken, Task<TranslateOutcome>> _translate;
    private readonly TargetPicker _target = new() { Width = 300 };
    private readonly RichTextBox _input;
    private readonly RichTextBox _output;
    private readonly Label _inputHint;
    private readonly Label _outputHint;
    private readonly Label _inputMeta;
    private readonly Label _outputMeta;
    private readonly CardPanel _inputCard;
    private readonly CardPanel _outputCard;
    private readonly Label _status;
    private readonly RoundedButton _go;
    private readonly RoundedButton _copy;
    private readonly RoundedButton _close;
    private readonly System.Windows.Forms.Timer _copiedTimer = new() { Interval = 1500 };
    private CancellationTokenSource? _pending;
    private bool _regionFallback;

    /// <param name="initialTarget">设置里选的翻译语言（<c>auto</c> 或语言代码）。</param>
    /// <param name="translate">(原文, 目标语言, 增量译文回调, 取消令牌) → 译文；API Key 没填、网络错都在这里抛 <see cref="TranslateException"/>。</param>
    public TranslateForm(string initialTarget, Func<string, string, IProgress<string>?, CancellationToken, Task<TranslateOutcome>> translate)
    {
        _translate = translate;
        _input = CreateEditor(readOnly: false, out _inputHint, out _inputMeta, out _inputCard, "原文", "0 字", "输入或粘贴要翻译的文字…");
        _output = CreateEditor(readOnly: true, out _outputHint, out _outputMeta, out _outputCard, "译文", "", "译文会显示在这里");

        _go = new RoundedButton
        {
            Text = "翻译", Kind = ButtonKind.Primary, MinWidth = 84, Font = _bodyFont, Margin = new Padding(8, 0, 0, 0),
        };
        _copy = new RoundedButton
        {
            Text = CopyLabel, MinWidth = 96, Font = _bodyFont, Enabled = false, Margin = new Padding(8, 0, 0, 0),
        };
        _close = new RoundedButton
        {
            Text = "关闭", MinWidth = 72, Font = _bodyFont,
        };
        _status = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = _bodyFont,
            ForeColor = TranslateUi.HintColor,
            BackColor = TranslateUi.WindowColor,
            Margin = new Padding(2, 0, 10, 0),
            AutoEllipsis = true,
            UseMnemonic = false,
        };

        FillTargets(initialTarget);

        Text = "翻译";
        Font = _bodyFont;
        BackColor = TranslateUi.WindowColor;
        ForeColor = TranslateUi.InkColor;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(600, 540);
        MinimumSize = new Size(500, 440);
        KeyPreview = true;
        DoubleBuffered = true;

        var header = new HeaderBar(_titleFont, _smallFont, _badgeFont);
        header.CloseClicked += (_, _) => Close();

        var targetLabel = new Label
        {
            Text = "译成",
            AutoSize = true,
            Font = _bodyFont,
            ForeColor = TranslateUi.HintColor,
            BackColor = TranslateUi.WindowColor,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 8, 0),
            UseMnemonic = false,
        };
        var shortcutHint = new Label
        {
            Text = "Ctrl + Enter 翻译 · Esc 关闭",
            AutoSize = true,
            Font = _smallFont,
            ForeColor = TranslateUi.PlaceholderColor,
            BackColor = TranslateUi.WindowColor,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(8, 0, 2, 0),
            UseMnemonic = false,
        };
        var toolbar = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = TranslateUi.WindowColor,
            Margin = new Padding(0, 0, 0, 12),
            Padding = new Padding(0),
        };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.Controls.Add(targetLabel, 0, 0);
        toolbar.Controls.Add(_target, 1, 0);
        toolbar.Controls.Add(shortcutHint, 2, 0);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            BackColor = TranslateUi.WindowColor,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        buttons.Controls.AddRange([_go, _copy, _close]);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = TranslateUi.WindowColor,
            Margin = new Padding(0, 14, 0, 0),
            Padding = new Padding(0),
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.Controls.Add(_status, 0, 0);
        footer.Controls.Add(buttons, 1, 0);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = TranslateUi.WindowColor,
            Padding = new Padding(20, 6, 20, 16),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(toolbar, 0, 1);
        root.Controls.Add(_inputCard, 0, 2);
        root.Controls.Add(_outputCard, 0, 3);
        root.Controls.Add(footer, 0, 4);
        Controls.Add(root);

        _go.Click += (_, _) => _ = TranslateAsync();
        _copy.Click += (_, _) => TranslateUi.CopyText(_output, _copy, _copiedTimer);
        _close.Click += (_, _) => Close();
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            _copy.Text = CopyLabel;
        };
        _input.TextChanged += (_, _) =>
        {
            _inputMeta.Text = $"{_input.TextLength} 字";
            UpdateInputHint();
        };
        _input.Enter += (_, _) => UpdateInputHint();
        _input.Leave += (_, _) => UpdateInputHint();
        _inputHint.Click += (_, _) => _input.Focus();
        _output.TextChanged += (_, _) => _outputHint.Visible = _output.TextLength == 0;
        _outputHint.Click += (_, _) => _output.Focus();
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
        _regionFallback = !TranslateDraw.TryRoundCorners(this);
        if (_regionFallback)
        {
            UpdateRoundedRegion();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_regionFallback)
        {
            UpdateRoundedRegion();
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        UpdateInputHint();
        _input.Focus();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _pending?.Cancel();
        base.OnFormClosed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            Close();
            return;
        }

        if (e.Control && e.KeyCode == Keys.Enter)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            _ = TranslateAsync();
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcHitTest)
        {
            base.WndProc(ref m);
            if ((int)m.Result == HtClient)
            {
                var lp = unchecked((int)(long)m.LParam);
                var screen = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                var hit = HitTestResize(PointToClient(screen));
                if (hit != 0)
                {
                    m.Result = hit;
                }
            }

            return;
        }

        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _copiedTimer.Stop();
            _copiedTimer.Dispose();
            _bodyFont.Dispose();
            _boldFont.Dispose();
            _contentFont.Dispose();
            _titleFont.Dispose();
            _smallFont.Dispose();
            _badgeFont.Dispose();
        }
    }

    private RichTextBox CreateEditor(
        bool readOnly,
        out Label hint,
        out Label meta,
        out CardPanel card,
        string section,
        string metaText,
        string placeholder)
    {
        var box = new RichTextBox
        {
            Multiline = true,
            ReadOnly = readOnly,
            BorderStyle = BorderStyle.None,
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            ForeColor = TranslateUi.InkColor,
            Font = _contentFont,
            AcceptsTab = false,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            WordWrap = true,
            DetectUrls = false,
            HideSelection = false,
        };

        var title = new Label
        {
            Text = section,
            AutoSize = true,
            Font = _boldFont,
            ForeColor = TranslateUi.HintColor,
            BackColor = Color.White,
            Margin = new Padding(0, 0, 0, 2),
            UseMnemonic = false,
        };
        meta = new Label
        {
            Text = metaText,
            AutoSize = true,
            Font = _smallFont,
            ForeColor = TranslateUi.PlaceholderColor,
            BackColor = Color.White,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 3, 4, 0),
            UseMnemonic = false,
        };
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.White,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(meta, 1, 0);

        var wrapper = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Margin = new Padding(0, 2, 0, 0),
        };
        wrapper.Controls.Add(box);
        hint = new Label
        {
            Text = placeholder,
            AutoSize = true,
            Font = _contentFont,
            ForeColor = TranslateUi.PlaceholderColor,
            BackColor = Color.White,
            Location = new Point(1, 1),
            UseMnemonic = false,
            Cursor = Cursors.IBeam,
        };
        wrapper.Controls.Add(hint);
        hint.BringToFront();

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.White,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(header, 0, 0);
        grid.Controls.Add(wrapper, 0, 1);

        card = new CardPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Padding(12, 8, 8, 8),
        };
        card.Controls.Add(grid);
        return box;
    }

    private void UpdateInputHint() =>
        _inputHint.Visible = _input.TextLength == 0 && !_input.Focused;

    private void UpdateRoundedRegion()
    {
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        var old = Region;
        using var path = TranslateDraw.RoundedRect(new RectangleF(0, 0, Width, Height), 10f);
        Region = new Region(path);
        old?.Dispose();
    }

    private int HitTestResize(Point pt)
    {
        var left = pt.X <= ResizeBorder;
        var right = pt.X >= ClientSize.Width - ResizeBorder;
        var top = pt.Y <= ResizeBorder;
        var bottom = pt.Y >= ClientSize.Height - ResizeBorder;
        if (top && left) return HtTopLeft;
        if (top && right) return HtTopRight;
        if (bottom && left) return HtBottomLeft;
        if (bottom && right) return HtBottomRight;
        if (left) return HtLeft;
        if (right) return HtRight;
        if (top) return HtTop;
        if (bottom) return HtBottom;
        return 0;
    }

    private void FillTargets(string initialTarget)
    {
        var items = new List<LanguageChoice> { new("自动（中文→英文，其他→中文）", TranslateProtocol.AutoTarget) };
        foreach (var language in TranslateProtocol.Languages)
        {
            items.Add(new LanguageChoice(language.Name, language.Code));
        }

        _target.SetItems(items, TranslateProtocol.NormalizeTarget(initialTarget));
    }

    private async Task TranslateAsync()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0)
        {
            SetStatus("先输入要翻译的文字", StatusKind.Hint);
            _input.Focus();
            return;
        }

        var target = _target.SelectedCode;
        _pending?.Cancel();
        var cts = new CancellationTokenSource();
        _pending = cts;
        _go.Enabled = false;
        _copy.Enabled = false;
        _output.Text = "";
        _outputMeta.Text = "";
        _copiedTimer.Stop();
        _copy.Text = CopyLabel;
        SetStatus("正在翻译…", StatusKind.Busy);
        var partial = new StringBuilder();
        var progress = new Progress<string>(delta =>
        {
            if (!ReferenceEquals(_pending, cts))
            {
                return;
            }

            partial.Append(delta);
            if (partial.Length > 0 && _status.Text == "正在翻译…")
            {
                SetStatus("正在译出…", StatusKind.Busy);
            }

            _output.Text = partial.ToString();
            _output.Select(_output.TextLength, 0);
        });
        try
        {
            var outcome = await _translate(text, target, progress, cts.Token);
            if (!ReferenceEquals(_pending, cts))
            {
                return;
            }

            _output.Text = outcome.Translation;
            _output.Select(0, 0);
            _copy.Enabled = outcome.Translation.Length > 0;
            _outputMeta.Text = TranslateProtocol.DisplayName(outcome.TargetLanguage);
            SetStatus($"已译成{TranslateProtocol.DisplayName(outcome.TargetLanguage)}", StatusKind.Ok);
        }
        catch (OperationCanceledException)
        {
        }
        catch (TranslateException ex)
        {
            if (ReferenceEquals(_pending, cts))
            {
                _output.Text = "";
                _outputMeta.Text = "";
                SetStatus(ex.Message, StatusKind.Error);
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_pending, cts))
            {
                _output.Text = "";
                _outputMeta.Text = "";
                SetStatus($"翻译失败：{ex.Message}", StatusKind.Error);
            }

            TranslateLog.Write($"窗口翻译异常：{ex.GetType().Name} {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_pending, cts))
            {
                _pending = null;
                _go.Enabled = true;
            }

            cts.Dispose();
        }
    }

    private void SetStatus(string text, StatusKind kind)
    {
        _status.ForeColor = kind switch
        {
            StatusKind.Busy => TranslateUi.AccentColor,
            StatusKind.Ok => TranslateUi.OkColor,
            StatusKind.Error => TranslateUi.ErrorColor,
            _ => TranslateUi.HintColor,
        };
        _status.Text = text;
    }

    private enum StatusKind
    {
        Hint,
        Busy,
        Ok,
        Error,
    }
}
