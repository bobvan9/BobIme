namespace BobIme.Shell.Translate;

/// <summary>
/// 翻译窗口：最上面选译成什么语言，中间输入或粘贴文字，下面显示译文，可一键复制。
/// 这个窗口不整窗放行：还要用输入法在这里打字；Ctrl+Enter 翻译，Esc 关闭。
/// </summary>
internal sealed class TranslateForm : Form
{
    private const string CopyLabel = "复制译文";

    private readonly Font _bodyFont = TranslateUi.BodyFont();
    private readonly Font _boldFont = TranslateUi.BoldFont();
    private readonly Font _contentFont = TranslateUi.ContentFont();
    private readonly Func<string, string, CancellationToken, Task<TranslateOutcome>> _translate;
    private readonly ComboBox _target = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        AutoSize = false,
        Width = 300,
        Margin = new Padding(8, 1, 0, 0),
    };
    private readonly TextBox _input;
    private readonly TextBox _output;
    private readonly Label _status = new()
    {
        AutoSize = true,
        Dock = DockStyle.Fill,
        ForeColor = TranslateUi.HintColor,
        Margin = new Padding(2, 6, 2, 0),
    };
    private readonly Button _go = new() { Text = "翻译", AutoSize = true };
    private readonly Button _copy = new() { Text = CopyLabel, AutoSize = true, Enabled = false };
    private readonly Button _close = new() { Text = "关闭", AutoSize = true };
    private readonly System.Windows.Forms.Timer _copiedTimer = new() { Interval = 1500 };
    private CancellationTokenSource? _pending;

    /// <param name="initialTarget">设置里选的翻译语言（<c>auto</c> 或语言代码）。</param>
    /// <param name="translate">(原文, 目标语言, 取消令牌) → 译文；API Key 没填、网络错都在这里抛 <see cref="TranslateException"/>。</param>
    public TranslateForm(string initialTarget, Func<string, string, CancellationToken, Task<TranslateOutcome>> translate)
    {
        _translate = translate;
        _input = TranslateUi.Box(readOnly: false, _contentFont);
        _output = TranslateUi.Box(readOnly: true, _contentFont);
        _input.PlaceholderText = "输入或粘贴要翻译的文字，Ctrl+Enter 翻译";

        FillTargets(initialTarget);

        Text = "翻译";
        Font = _bodyFont;
        BackColor = TranslateUi.PanelColor;
        ForeColor = TranslateUi.InkColor;
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        MinimizeBox = false;
        ClientSize = new Size(540, 420);
        MinimumSize = new Size(420, 340);

        var targetRow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 2),
        };
        targetRow.Controls.Add(new Label { Text = "译成", AutoSize = true, Margin = new Padding(2, 4, 0, 0) });
        targetRow.Controls.Add(_target);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 8, 0, 0),
        };
        buttons.Controls.AddRange([_go, _copy, _close]);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            BackColor = TranslateUi.PanelColor,
            Padding = new Padding(14, 12, 14, 10),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(targetRow, 0, 0);
        root.Controls.Add(TranslateUi.SectionLabel("原文", _boldFont), 0, 1);
        root.Controls.Add(_input, 0, 2);
        root.Controls.Add(TranslateUi.SectionLabel("译文", _boldFont), 0, 3);
        root.Controls.Add(_output, 0, 4);
        root.Controls.Add(_status, 0, 5);
        root.Controls.Add(buttons, 0, 6);
        Controls.Add(root);

        CancelButton = _close;
        _close.Click += (_, _) => Close();
        _go.Click += (_, _) => _ = TranslateAsync();
        _copy.Click += (_, _) => TranslateUi.CopyText(_output, _copy, _copiedTimer);
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            _copy.Text = CopyLabel;
        };
        _input.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                _ = TranslateAsync();
            }
        };
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _input.Focus();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _pending?.Cancel();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _copiedTimer.Stop();
            _copiedTimer.Dispose();
            _bodyFont.Dispose();
            _boldFont.Dispose();
            _contentFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private void FillTargets(string initialTarget)
    {
        var normalized = TranslateProtocol.NormalizeTarget(initialTarget);
        _target.Items.Add(new LanguageOption("自动（中文→英文，其他→中文）", TranslateProtocol.AutoTarget));
        foreach (var language in TranslateProtocol.Languages)
        {
            _target.Items.Add(new LanguageOption(language.Name, language.Code));
        }

        _target.SelectedIndex = 0;
        for (var i = 0; i < _target.Items.Count; i++)
        {
            if (((LanguageOption)_target.Items[i]!).Code == normalized)
            {
                _target.SelectedIndex = i;
                break;
            }
        }
    }

    private async Task TranslateAsync()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0)
        {
            SetStatus("先输入要翻译的文字", error: false);
            _input.Focus();
            return;
        }

        var target = (_target.SelectedItem as LanguageOption)?.Code ?? TranslateProtocol.AutoTarget;
        _pending?.Cancel();
        var cts = new CancellationTokenSource();
        _pending = cts;
        _go.Enabled = false;
        _copy.Enabled = false;
        _output.Text = "";
        _copiedTimer.Stop();
        _copy.Text = CopyLabel;
        SetStatus("正在翻译…", error: false);
        try
        {
            var outcome = await _translate(text, target, cts.Token);
            if (!ReferenceEquals(_pending, cts))
            {
                return;
            }

            _output.Text = outcome.Translation;
            _output.Select(0, 0);
            _copy.Enabled = outcome.Translation.Length > 0;
            SetStatus($"已译成{TranslateProtocol.DisplayName(outcome.TargetLanguage)}", error: false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (TranslateException ex)
        {
            if (ReferenceEquals(_pending, cts))
            {
                SetStatus(ex.Message, error: true);
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_pending, cts))
            {
                SetStatus($"翻译失败：{ex.Message}", error: true);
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

    private void SetStatus(string text, bool error)
    {
        _status.ForeColor = error ? TranslateUi.ErrorColor : TranslateUi.HintColor;
        _status.Text = text;
    }

    /// <summary>下拉框的一项：显示名字，取值是协议语言代码（或 auto）。</summary>
    private sealed record LanguageOption(string Text, string Code)
    {
        public override string ToString() => Text;
    }
}
