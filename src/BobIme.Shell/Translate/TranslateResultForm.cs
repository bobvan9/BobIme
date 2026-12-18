namespace BobIme.Shell.Translate;

/// <summary>
/// 截图翻译的结果窗：先显示「正在识别文字…」，识别出原文后显示原文、状态变「正在翻译…」，
/// 译文到了再显示译文；出错时状态行变红写原因，已识别出的原文照留。
/// 这个窗口在前台时钩子整窗放行（只读窗口，不用输入法），Esc 关闭。
/// </summary>
internal sealed class TranslateResultForm : Form
{
    private const string CopyLabel = "复制译文";

    private readonly Font _bodyFont = TranslateUi.BodyFont();
    private readonly Font _boldFont = TranslateUi.BoldFont();
    private readonly Font _contentFont = TranslateUi.ContentFont();
    private readonly Label _status = new()
    {
        AutoSize = true,
        ForeColor = TranslateUi.HintColor,
        Margin = new Padding(2, 0, 0, 2),
    };
    private readonly TextBox _source;
    private readonly TextBox _output;
    private readonly Button _copy = new() { Text = CopyLabel, AutoSize = true, Enabled = false };
    private readonly Button _close = new() { Text = "关闭", AutoSize = true };
    private readonly System.Windows.Forms.Timer _copiedTimer = new() { Interval = 1500 };

    public TranslateResultForm()
    {
        _source = TranslateUi.Box(readOnly: true, _contentFont);
        _output = TranslateUi.Box(readOnly: true, _contentFont);

        Text = "截图翻译";
        Font = _bodyFont;
        BackColor = TranslateUi.PanelColor;
        ForeColor = TranslateUi.InkColor;
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        MinimizeBox = false;
        ClientSize = new Size(600, 460);
        MinimumSize = new Size(440, 320);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 10, 0, 0),
        };
        buttons.Controls.AddRange([_copy, _close]);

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
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(_status, 0, 0);
        root.Controls.Add(TranslateUi.SectionLabel("原文", _boldFont), 0, 1);
        root.Controls.Add(_source, 0, 2);
        root.Controls.Add(TranslateUi.SectionLabel("译文", _boldFont), 0, 3);
        root.Controls.Add(_output, 0, 4);
        root.Controls.Add(buttons, 0, 5);
        Controls.Add(root);

        CancelButton = _close;
        _close.Click += (_, _) => Close();
        _copy.Click += (_, _) => TranslateUi.CopyText(_output, _copy, _copiedTimer);
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            _copy.Text = CopyLabel;
        };
    }

    /// <summary>新一轮截图翻译开始：清空上一张的原文、译文，状态写「正在识别文字…」。</summary>
    public void BeginProgress(string status)
    {
        _source.Text = "";
        _output.Text = "";
        _copy.Enabled = false;
        _copiedTimer.Stop();
        _copy.Text = CopyLabel;
        _status.ForeColor = TranslateUi.HintColor;
        _status.Text = status;
    }

    /// <summary>识别出原文了：原文放进上面那格，状态改成下一步的说法。</summary>
    public void SetSource(string source, string status)
    {
        _source.Text = source;
        _source.Select(0, 0);
        _status.ForeColor = TranslateUi.HintColor;
        _status.Text = status;
    }

    public void ShowResult(string source, string translation, string note)
    {
        _source.Text = source;
        _source.Select(0, 0);
        _output.Text = translation;
        _output.Select(0, 0);
        _copy.Enabled = translation.Length > 0;
        _status.ForeColor = TranslateUi.OkColor;
        _status.Text = note;
    }

    /// <summary>出错：状态行变红写原因；原文（如果已经识别出来）留着不动。</summary>
    public void ShowError(string message)
    {
        _output.Text = "";
        _copy.Enabled = false;
        _status.ForeColor = TranslateUi.ErrorColor;
        _status.Text = message;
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
}
