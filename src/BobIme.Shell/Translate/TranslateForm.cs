using System.Text;

namespace BobIme.Shell.Translate;

/// <summary>
/// 翻译窗口：无边框圆角卡片式界面，顶栏选译成什么语言；引擎用一排并列的复选框多选，设置里的引擎默认勾上，
/// 勾几个就并排显示几个引擎的结果框（每框可单独复制），方便对照不同引擎的译文；对某个结果不满意时再勾一个引擎，
/// 新结果框会接着弹出来并自动译一遍。这个窗口不整窗放行（还要用输入法在这里打字）；Ctrl+Enter 翻译，Esc 关闭。
/// </summary>
internal sealed class TranslateForm : Form
{
    private const string CopyLabel = "复制";
    private const string CopiedLabel = "已复制";
    private const string IdleHint = "译文会显示在这里";
    private const string BusyHint = "正在翻译…";
    private const int ResizeBorder = 7;
    private const int ResultGap = 8;
    private const int MinResultCardWidth = 220;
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
    private readonly Func<TranslateChoice, string, string, IProgress<string>?, CancellationToken, Task<TranslateOutcome>> _translate;
    private readonly TargetPicker _target = new() { Width = 300 };
    private readonly List<EngineEntry> _entries = [];
    private readonly RichTextBox _input;
    private readonly Label _inputHint;
    private readonly Label _inputMeta;
    private readonly CardPanel _inputCard;
    private readonly Panel _resultsHost = new()
    {
        Dock = DockStyle.Fill,
        BackColor = TranslateUi.WindowColor,
        Margin = new Padding(0),
    };
    private readonly Label _resultsHint;
    private readonly Label _status;
    private readonly RoundedButton _go;
    private readonly RoundedButton _close;
    private bool _regionFallback;

    /// <param name="initialTarget">设置里选的翻译语言（<c>auto</c> 或语言代码）。</param>
    /// <param name="initialEngine">设置里选的翻译引擎，对应复选框默认勾上。</param>
    /// <param name="translate">(引擎, 原文, 目标语言, 增量译文回调, 取消令牌) → 译文；凭据没填、网络错都在这里抛 <see cref="TranslateException"/>。</param>
    public TranslateForm(
        string initialTarget,
        TranslateChoice initialEngine,
        Func<TranslateChoice, string, string, IProgress<string>?, CancellationToken, Task<TranslateOutcome>> translate)
    {
        _translate = translate;
        _input = CreateEditor(readOnly: false, out _inputHint, out _inputMeta, out _inputCard, "原文", "0 字", "输入或粘贴要翻译的文字…");

        _go = new RoundedButton
        {
            Text = "翻译", Kind = ButtonKind.Primary, MinWidth = 84, Font = _bodyFont, Margin = new Padding(8, 0, 0, 0),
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
        ClientSize = new Size(640, 600);
        MinimumSize = new Size(520, 440);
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
        var engineLabel = new Label
        {
            Text = "引擎",
            AutoSize = true,
            Font = _bodyFont,
            ForeColor = TranslateUi.HintColor,
            BackColor = TranslateUi.WindowColor,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 12, 8, 0),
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

        _resultsHint = new Label
        {
            Text = "勾选上方引擎后点「翻译」，可同时查看多家译文并对照",
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = _bodyFont,
            ForeColor = TranslateUi.PlaceholderColor,
            BackColor = TranslateUi.WindowColor,
            UseMnemonic = false,
            Visible = false,
        };
        _resultsHost.Controls.Add(_resultsHint);

        var engineRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = TranslateUi.WindowColor,
            Margin = new Padding(0, 12, 0, 0),
            Padding = new Padding(0),
        };
        foreach (var (choice, shortName, _) in TranslateEngineChoices.All)
        {
            var card = CreateResultCard(choice, out var title, out var box, out var hint, out var meta, out var copy, out var copyTimer);
            var check = new CheckBox
            {
                Text = shortName,
                AutoSize = true,
                Font = _bodyFont,
                ForeColor = TranslateUi.InkColor,
                BackColor = TranslateUi.WindowColor,
                UseMnemonic = false,
                Cursor = Cursors.Hand,
                Checked = choice == initialEngine,
                Margin = new Padding(0, 0, 16, 0),
            };
            var entry = new EngineEntry
            {
                Choice = choice,
                Check = check,
                Card = card,
                Title = title,
                Box = box,
                Hint = hint,
                Meta = meta,
                Copy = copy,
                CopyTimer = copyTimer,
            };
            card.Visible = entry.Check.Checked;
            copy.Click += (_, _) => TranslateUi.CopyText(entry.Box, entry.Copy, entry.CopyTimer);
            copyTimer.Tick += (_, _) =>
            {
                copyTimer.Stop();
                entry.Copy.Text = CopyLabel;
            };
            hint.Click += (_, _) => entry.Box.Focus();
            check.CheckedChanged += (_, _) => OnEngineToggled(entry);
            engineRow.Controls.Add(check);
            _resultsHost.Controls.Add(card);
            _entries.Add(entry);
        }

        var toolbar = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 2,
            BackColor = TranslateUi.WindowColor,
            Margin = new Padding(0, 0, 0, 12),
            Padding = new Padding(0),
        };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        toolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        toolbar.Controls.Add(targetLabel, 0, 0);
        toolbar.Controls.Add(_target, 1, 0);
        toolbar.Controls.Add(shortcutHint, 2, 0);
        toolbar.Controls.Add(engineLabel, 0, 1);
        toolbar.Controls.Add(engineRow, 1, 1);
        toolbar.SetColumnSpan(engineRow, 2);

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
        buttons.Controls.AddRange([_go, _close]);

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
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(toolbar, 0, 1);
        root.Controls.Add(_inputCard, 0, 2);
        root.Controls.Add(_resultsHost, 0, 3);
        root.Controls.Add(footer, 0, 4);
        Controls.Add(root);

        _go.Click += (_, _) => _ = TranslateAllAsync();
        _close.Click += (_, _) => Close();
        _input.TextChanged += (_, _) =>
        {
            _inputMeta.Text = $"{_input.TextLength} 字";
            UpdateInputHint();
        };
        _input.Enter += (_, _) => UpdateInputHint();
        _input.Leave += (_, _) => UpdateInputHint();
        _inputHint.Click += (_, _) => _input.Focus();
        _resultsHost.Resize += (_, _) => LayoutResults();
        LayoutResults();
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
        LayoutResults();
        _input.Focus();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        foreach (var entry in _entries)
        {
            entry.Pending?.Cancel();
        }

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
            _ = TranslateAllAsync();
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
            foreach (var entry in _entries)
            {
                entry.CopyTimer.Stop();
                entry.CopyTimer.Dispose();
            }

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

    private CardPanel CreateResultCard(
        TranslateChoice choice,
        out Label title,
        out RichTextBox box,
        out Label hint,
        out Label meta,
        out RoundedButton copy,
        out System.Windows.Forms.Timer copyTimer)
    {
        box = new RichTextBox
        {
            Multiline = true,
            ReadOnly = true,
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

        title = new Label
        {
            Text = TranslateEngineChoices.CardTitle(choice),
            AutoSize = true,
            Font = _boldFont,
            ForeColor = TranslateUi.InkColor,
            BackColor = Color.White,
            Margin = new Padding(0, 3, 0, 0),
            UseMnemonic = false,
        };
        meta = new Label
        {
            Text = "",
            AutoSize = true,
            Font = _smallFont,
            ForeColor = TranslateUi.PlaceholderColor,
            BackColor = Color.White,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 5, 4, 0),
            UseMnemonic = false,
        };
        copy = new RoundedButton
        {
            Text = CopyLabel,
            MinWidth = 52,
            Height = 24,
            Font = _smallFont,
            SurfaceColor = Color.White,
            Enabled = false,
            Margin = new Padding(6, 0, 2, 0),
        };
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.White,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(meta, 1, 0);
        header.Controls.Add(copy, 2, 0);

        var wrapper = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Margin = new Padding(0, 2, 0, 0),
        };
        wrapper.Controls.Add(box);
        hint = new Label
        {
            Text = IdleHint,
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

        var card = new CardPanel
        {
            Margin = new Padding(0),
            Padding = new Padding(12, 8, 8, 8),
        };
        card.Controls.Add(grid);
        copyTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        return card;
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

    private void OnEngineToggled(EngineEntry entry)
    {
        if (entry.Check.Checked)
        {
            ResetCard(entry);
            entry.Card.Visible = true;
            EnsureWidthForCards();
            LayoutResults();
            var text = _input.Text.Trim();
            if (text.Length > 0)
            {
                _ = TranslateEntryAsync(entry, text, _target.SelectedCode);
            }
            else
            {
                RefreshOverallStatus();
            }

            return;
        }

        entry.Pending?.Cancel();
        entry.Running = false;
        entry.Card.Visible = false;
        ResetCard(entry);
        LayoutResults();
        RefreshOverallStatus();
    }

    private void EnsureWidthForCards()
    {
        var count = _entries.Count(e => e.Check.Checked);
        if (count <= 1)
        {
            return;
        }

        var needed = 40 + count * MinResultCardWidth + (count - 1) * ResultGap;
        if (ClientSize.Width >= needed)
        {
            return;
        }

        var area = Screen.FromControl(this).WorkingArea;
        var target = Math.Min(needed, area.Width);
        if (target <= ClientSize.Width)
        {
            return;
        }

        if (Right + (target - ClientSize.Width) > area.Right)
        {
            Left = Math.Max(area.Left, area.Right - target);
        }

        ClientSize = new Size(target, ClientSize.Height);
    }

    private void LayoutResults()
    {
        var cards = _entries.Where(e => e.Check.Checked).Select(e => e.Card).ToList();
        var width = _resultsHost.ClientSize.Width;
        var height = _resultsHost.ClientSize.Height;
        _resultsHint.Visible = cards.Count == 0;
        if (cards.Count == 0)
        {
            _resultsHint.Bounds = new Rectangle(0, 0, Math.Max(1, width), Math.Max(1, height));
            return;
        }

        var cardWidth = Math.Max(1, (width - ResultGap * (cards.Count - 1)) / cards.Count);
        var x = 0;
        for (var i = 0; i < cards.Count; i++)
        {
            var w = i == cards.Count - 1 ? width - x : cardWidth;
            cards[i].Bounds = new Rectangle(x, 0, Math.Max(1, w), Math.Max(1, height));
            x += w + ResultGap;
        }
    }

    private static void ShowHint(EngineEntry entry, string text, Color color)
    {
        entry.Hint.Text = text;
        entry.Hint.ForeColor = color;
        entry.Hint.Visible = true;
        entry.Hint.BringToFront();
    }

    private void ResetCard(EngineEntry entry)
    {
        entry.Box.ForeColor = TranslateUi.InkColor;
        entry.Box.Text = "";
        entry.Meta.Text = "";
        entry.Copy.Enabled = false;
        entry.CopyTimer.Stop();
        entry.Copy.Text = CopyLabel;
        entry.Failed = false;
        entry.LanguageName = "";
        ShowHint(entry, IdleHint, TranslateUi.PlaceholderColor);
    }

    private void ShowEntryError(EngineEntry entry, string message)
    {
        entry.Failed = true;
        entry.LanguageName = "";
        entry.Meta.Text = "";
        entry.Copy.Enabled = false;
        entry.Hint.Visible = false;
        entry.Box.ForeColor = TranslateUi.ErrorColor;
        entry.Box.Text = message;
        entry.Box.Select(0, 0);
    }

    private async Task TranslateAllAsync()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0)
        {
            SetStatus("先输入要翻译的文字", StatusKind.Hint);
            _input.Focus();
            return;
        }

        var checkedEntries = _entries.Where(e => e.Check.Checked).ToList();
        if (checkedEntries.Count == 0)
        {
            SetStatus("至少勾选一个翻译引擎", StatusKind.Hint);
            return;
        }

        var target = _target.SelectedCode;
        var tasks = new Task[checkedEntries.Count];
        for (var i = 0; i < checkedEntries.Count; i++)
        {
            tasks[i] = TranslateEntryAsync(checkedEntries[i], text, target);
        }

        await Task.WhenAll(tasks);
    }

    private async Task TranslateEntryAsync(EngineEntry entry, string text, string target)
    {
        entry.Pending?.Cancel();
        var cts = new CancellationTokenSource();
        entry.Pending = cts;
        entry.Running = true;
        entry.Failed = false;
        entry.LanguageName = "";
        entry.Box.ForeColor = TranslateUi.InkColor;
        entry.Box.Text = "";
        entry.Meta.Text = "";
        entry.Copy.Enabled = false;
        entry.CopyTimer.Stop();
        entry.Copy.Text = CopyLabel;
        ShowHint(entry, BusyHint, TranslateUi.HintColor);
        RefreshOverallStatus();
        var partial = new StringBuilder();
        var progress = new Progress<string>(delta =>
        {
            if (!ReferenceEquals(entry.Pending, cts))
            {
                return;
            }

            partial.Append(delta);
            entry.Hint.Visible = false;
            entry.Box.Text = partial.ToString();
            entry.Box.Select(entry.Box.TextLength, 0);
        });
        try
        {
            var outcome = await _translate(entry.Choice, text, target, progress, cts.Token);
            if (!ReferenceEquals(entry.Pending, cts))
            {
                return;
            }

            entry.Box.ForeColor = TranslateUi.InkColor;
            entry.Box.Text = outcome.Translation;
            entry.Box.Select(0, 0);
            var hasText = outcome.Translation.Length > 0;
            entry.Hint.Visible = !hasText;
            if (!hasText)
            {
                ShowHint(entry, IdleHint, TranslateUi.PlaceholderColor);
            }

            entry.Copy.Enabled = hasText;
            entry.LanguageName = TranslateProtocol.DisplayName(outcome.TargetLanguage);
            entry.Meta.Text = entry.LanguageName;
        }
        catch (OperationCanceledException)
        {
        }
        catch (TranslateException ex)
        {
            if (ReferenceEquals(entry.Pending, cts))
            {
                ShowEntryError(entry, ex.Message);
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(entry.Pending, cts))
            {
                ShowEntryError(entry, $"翻译失败：{ex.Message}");
            }

            TranslateLog.Write($"窗口翻译异常（{TranslateEngineChoices.CardTitle(entry.Choice)}）：{ex.GetType().Name} {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(entry.Pending, cts))
            {
                entry.Pending = null;
                entry.Running = false;
            }

            cts.Dispose();
            RefreshOverallStatus();
        }
    }

    private void RefreshOverallStatus()
    {
        var active = _entries.Where(e => e.Check.Checked).ToList();
        var running = active.Count(e => e.Running);
        if (running > 0)
        {
            SetStatus(running > 1 ? $"正在翻译（{running} 个引擎）…" : BusyHint, StatusKind.Busy);
            _go.Enabled = false;
            return;
        }

        _go.Enabled = true;
        if (active.Count == 0)
        {
            SetStatus("", StatusKind.Hint);
            return;
        }

        var failed = active.Count(e => e.Failed);
        var done = active.Where(e => !e.Failed && e.LanguageName.Length > 0).ToList();
        if (failed == 0 && done.Count > 0)
        {
            SetStatus($"已译成{done[0].LanguageName}", StatusKind.Ok);
        }
        else if (failed > 0 && done.Count == 0)
        {
            SetStatus("翻译失败", StatusKind.Error);
        }
        else if (failed > 0)
        {
            SetStatus($"{failed} 个引擎翻译失败", StatusKind.Error);
        }
        else
        {
            SetStatus("", StatusKind.Hint);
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

    private sealed class EngineEntry
    {
        public required TranslateChoice Choice { get; init; }
        public required CheckBox Check { get; init; }
        public required CardPanel Card { get; init; }
        public required Label Title { get; init; }
        public required RichTextBox Box { get; init; }
        public required Label Hint { get; init; }
        public required Label Meta { get; init; }
        public required RoundedButton Copy { get; init; }
        public required System.Windows.Forms.Timer CopyTimer { get; init; }
        public CancellationTokenSource? Pending { get; set; }
        public bool Running { get; set; }
        public bool Failed { get; set; }
        public string LanguageName { get; set; } = "";
    }

    private enum StatusKind
    {
        Hint,
        Busy,
        Ok,
        Error,
    }
}
