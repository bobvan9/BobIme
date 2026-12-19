using System.Drawing.Drawing2D;
using BobIme.Core;
using BobIme.Shell.Speech;
using BobIme.Shell.Translate;

namespace BobIme.Shell;

/// <summary>
/// 托盘「设置…」的界面。改的是传进来那份配置的副本：保存才回写并落盘，取消就丢掉。
/// 启动档位和启动标点档只记进文件，下次启动才生效；其余几项保存后当场接上。
/// </summary>
internal sealed class SettingsForm : Form
{
    private static readonly Color PanelColor = Color.FromArgb(0xF9, 0xF9, 0xF9);
    private static readonly Color InkColor = Color.FromArgb(0x1F, 0x1F, 0x1F);
    private static readonly Color TitleColor = Color.FromArgb(0x0F, 0x6C, 0xBD);
    private static readonly Color HintColor = Color.FromArgb(0x6E, 0x76, 0x81);
    private static readonly Color OkColor = Color.FromArgb(0x10, 0x7C, 0x10);
    private static readonly Color ErrorColor = Color.FromArgb(0xB4, 0x23, 0x18);

    /// <summary>并排两块时，说明文字按一列那么宽折行。</summary>
    private const int BlockNoteWrap = 560;

    /// <summary>独占一行那几块的折行宽度，窗口宽度由它管着，别被最长的那句撑开。</summary>
    private const int WideNoteWrap = 1160;

    private readonly Font _bodyFont = new("Microsoft YaHei UI", 9.75f);
    private readonly Font _boldFont = new("Microsoft YaHei UI", 9.75f, FontStyle.Bold);
    private readonly bool _hasPinyin;
    private readonly TabControl _tabs = new();
    private readonly List<TableLayoutPanel> _pageGrids = [];
    private TabPage? _translatePage;

    /// <summary>当前那一页的表格；<see cref="BeginPage"/> 换页时整个换掉。</summary>
    private TableLayoutPanel _outer = PageGrid();

    /// <summary>攒着还没摆进外层那行的区域，<see cref="Flush"/> 把它们并排成一行。</summary>
    private readonly List<TableLayoutPanel> _pending = [];

    /// <summary>当前正在往里加行的那一块。</summary>
    private TableLayoutPanel _grid = BlockPanel();

    private int _noteWrap = BlockNoteWrap;
    private int _row;

    /// <summary>一页的内层表格：和原来整张窗口那层一样两列，块的并排、单块跨两列的排法都不变。</summary>
    private static TableLayoutPanel PageGrid()
    {
        var grid = new TableLayoutPanel
        {
            AutoSize = true,
            ColumnCount = 2,
            BackColor = PanelColor,
            Padding = new Padding(12, 10, 12, 8),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return grid;
    }

    /// <summary>一块区域自己的表：左标签、右控件两列，行高随内容。</summary>
    private static TableLayoutPanel BlockPanel()
    {
        var panel = new TableLayoutPanel
        {
            AutoSize = true,
            ColumnCount = 2,
            BackColor = PanelColor,
            Margin = new Padding(0, 0, 12, 0),
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return panel;
    }

    private readonly RadioButton _modeEnglish = Mode("英文输入", InputMode.English);
    private readonly RadioButton _modeWubi = Mode("五笔输入", InputMode.Wubi);
    private readonly RadioButton _modePinyin = Mode("拼音输入", InputMode.Pinyin);
    private readonly RadioButton _modeMixed = Mode("混合输入", InputMode.Mixed);
    private readonly RadioButton _punctChinese = new() { Text = "中文标点", AutoSize = true, Tag = true };
    private readonly RadioButton _punctEnglish = new() { Text = "英文标点", AutoSize = true, Tag = false };
    private readonly CheckBox _commitCode = new() { Text = "切换为英文时，原中文编码直接上屏", AutoSize = true };
    private readonly KeyBox _englishKey = new();
    private readonly KeyBox _punctKey = new();
    private readonly KeyBox _enableKey = new();
    private readonly KeyBox _voiceKey = new(anyKey: true);
    private readonly CheckBox _voiceEnabled = new() { Text = "启用语音输入", AutoSize = true };
    private readonly bool _hasMicrophone = MicrophoneCapture.HasDevice;
    private readonly Label _voiceGateHint = new()
    {
        AutoSize = true,
        MaximumSize = new Size(BlockNoteWrap, 0),
        ForeColor = ErrorColor,
        Margin = new Padding(0, 2, 0, 6),
        Visible = false,
    };
    private readonly RadioButton _voiceHold = new() { Text = "按住说话，松开结束", AutoSize = true, Tag = VoiceTriggerMode.Hold };
    private readonly RadioButton _voiceToggle = new() { Text = "按一下开始，再按一下结束", AutoSize = true, Tag = VoiceTriggerMode.Toggle };
    private readonly RadioButton _voiceWhole = new() { Text = "说完后整句出字", AutoSize = true, Tag = VoiceOutputMode.Whole };
    private readonly RadioButton _voiceLive = new() { Text = "边说边出字", AutoSize = true, Tag = VoiceOutputMode.Live };
    private readonly CheckBox _voiceSmooth = new() { Text = "自动去掉语气词、停顿词和重复词", AutoSize = true };
    private readonly TextBox _voiceApiKey = new()
    {
        UseSystemPasswordChar = true,
        Width = 360,
        PlaceholderText = "粘贴豆包语音控制台的 API Key",
        Margin = new Padding(0, 2, 0, 2),
    };
    private readonly TextBox _voiceResource = new() { Width = 360, Margin = new Padding(0, 2, 0, 2) };
    private readonly CheckBox _translateEnabled = new() { Text = "启用翻译", AutoSize = true };
    private readonly KeyBox _translateShotKey = new();
    private readonly KeyBox _translateWindowKey = new();
    private readonly ComboBox _translateTarget = Picker();
    private readonly NumericUpDown _translateFontPt = new()
    {
        Minimum = TranslateLayout.MinOverlayFontPt,
        Maximum = TranslateLayout.MaxOverlayFontPt,
        Increment = 1,
        TextAlign = HorizontalAlignment.Left,
        Width = 64,
    };
    private readonly TextBox _translateApiKey = new()
    {
        UseSystemPasswordChar = true,
        Width = 360,
        PlaceholderText = "粘贴火山方舟控制台的 API Key",
        Margin = new Padding(0, 2, 0, 2),
    };
    private readonly Button _micButton = new() { Text = "测试麦克风", AutoSize = true };
    private readonly MicMeter _micMeter = new();
    private readonly Label _micResult = new()
    {
        Text = $"点「测试麦克风」，对着麦克风说句话，约 {MicrophoneTest.DurationMilliseconds / 1000} 秒出结果。",
        AutoSize = true,
        MaximumSize = new Size(BlockNoteWrap, 0),
        ForeColor = HintColor,
        Margin = new Padding(0, 2, 0, 6),
    };
    private readonly System.Windows.Forms.Timer _micTimer = new() { Interval = 50 };
    private MicrophoneTest? _micTest;
    private long _micDeadline;
    private readonly NumericUpDown _pageSize = new()
    {
        Minimum = 3,
        Maximum = 9,
        Increment = 1,
        TextAlign = HorizontalAlignment.Left,
        Width = 64,
    };
    private readonly ComboBox _pageKeys = Picker();
    private readonly ComboBox _candidatePlacement = Picker();
    private readonly ComboBox _placement = Picker();
    private readonly CheckBox _trayDouble = new() { Text = "托盘图标双击打开符号面板", AutoSize = true };
    private readonly DataGridView _rules = RuleGrid();
    private readonly Button _ruleDelete = new() { Text = "删除一行", AutoSize = true };
    /// <summary>导出导入的回话带整条路径，区域宽度已经定死了，给它封顶让长路径折行而不是顶出界。</summary>
    private readonly Label _fileHint = new()
    {
        AutoSize = true,
        MaximumSize = new Size(BlockNoteWrap, 0),
        ForeColor = HintColor,
    };
    private readonly WordOrderPanel _wubiOrders;
    private readonly WordOrderPanel _pinyinOrders;
    private readonly Func<string, CandidateSource, IReadOnlyList<Candidate>> _candidateLookup;

    /// <summary>
    /// 规则表：一行一个程序，左边填程序名、中间选档位、右边勾「整窗放行」。
    /// 增行靠按钮、删行用 Del，所以不给表格自带的那条空白新行（它会把「当前行」始终占住）。
    /// </summary>
    private static DataGridView RuleGrid()
    {
        var name = new DataGridViewTextBoxColumn
        {
            HeaderText = "程序名",
            Name = "name",
            ToolTipText = "只认文件名，wow、Wow.exe、整条路径都算同一个",
            Width = 320,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        };
        var mode = new DataGridViewComboBoxColumn
        {
            HeaderText = "档位",
            Name = "mode",
            DataSource = WindowModeInfo.DisplayNames,
            Width = 88,
            FlatStyle = FlatStyle.Flat,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            Resizable = DataGridViewTriState.False,
        };
        var pass = new DataGridViewCheckBoxColumn
        {
            HeaderText = "整窗放行",
            Name = "pass",
            ToolTipText = "该程序在前台时键盘钩子不介入任何按键，切换快捷键全部交还给它",
            Width = 88,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            Resizable = DataGridViewTriState.False,
        };
        var grid = new DataGridView
        {
            Columns = { name, mode, pass },
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = true,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            AutoGenerateColumns = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            BackgroundColor = PanelColor,
            BorderStyle = BorderStyle.FixedSingle,
            GridColor = Color.FromArgb(0xDD, 0xDD, 0xDD),
            Width = 504,
            Height = 122,
        };
        // 勾选框那格要当场提交，不然等失去焦点才落到档位那一格上，界面看着像慢半拍。
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty)
            {
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            }
        };
        grid.CellValueChanged += (_, e) =>
        {
            if (e.RowIndex >= 0)
            {
                LockModeCell(grid.Rows[e.RowIndex]);
            }
        };
        return grid;
    }

    /// <summary>勾了整窗放行的那一行，档位那一列不管用，就把格子灰掉，免得填出一个自相矛盾的组合。</summary>
    private static void LockModeCell(DataGridViewRow row)
    {
        var pass = row.Cells[2].Value is true;
        row.Cells[1].ReadOnly = pass;
        row.Cells[1].Style.ForeColor = pass ? HintColor : SystemColors.WindowText;
    }

    /// <param name="lastForegroundExe">打开设置之前那个在前台程序的文件名，给「填成一条规则」按钮用；读不到就是 null。</param>
    /// <param name="candidateLookup">按编码和来源查当前候选，给「五笔词序」「拼音词序」两块各列自己那一侧的次序。</param>
    /// <param name="apiKey">本机存的豆包语音 API Key；它只跟着这台机器走，恢复默认、导入配置都不动它。</param>
    /// <param name="translateApiKey">本机存的豆包翻译 API Key，待遇同上。</param>
    public SettingsForm(AppSettings settings, bool hasPinyin, string? lastForegroundExe, Func<string, CandidateSource, IReadOnlyList<Candidate>> candidateLookup, string apiKey, string translateApiKey)
    {
        _hasPinyin = hasPinyin;
        _candidateLookup = candidateLookup;
        Settings = settings.Clone();

        Text = "Bob 五笔 设置";
        Font = _bodyFont;
        BackColor = PanelColor;
        ForeColor = InkColor;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        // 设置项多了，一页铺不下，分成六页：常规、候选、词序、按程序定档、语音、翻译（末尾再加只读的说明、关于两页）。
        // 每页里还是原来那套排法：BeginBlock/Flush 把两块并排成一行，只攒一块就跨两列。
        BeginPage("常规");
        BeginBlock(BlockNoteWrap, "启动档位");
        AddRow("输入档", ModePanel());
        AddRow("标点档", PunctPanel());
        AddRow("", _commitCode);
        AddRow("", Note("前两档在下次启动程序时生效，当前档位随时能在托盘菜单里切；切英文上屏这条保存后当场生效。"));

        BeginBlock(BlockNoteWrap, "快捷键");
        AddRow("切换中英输入", KeyPanel(_englishKey));
        AddRow("切换中英标点", KeyPanel(_punctKey));
        AddRow("启用/停用输入法", KeyPanel(_enableKey));
        AddRow("", Note("在框里按下组合键即可记下；单按 Ctrl、Alt、Shift 记成「单敲」，Esc 取消。"));
        Flush();

        BeginBlock(BlockNoteWrap, "符号面板");
        AddRow("出现位置", _placement);
        AddRow("", _trayDouble);

        BeginBlock(BlockNoteWrap, "配置文件");
        var path = new Label
        {
            Text = AppSettings.FilePath,
            AutoSize = true,
            ForeColor = HintColor,
            Margin = new Padding(0, 4, 8, 0),
        };
        var export = new Button { Text = "导出配置…", AutoSize = true };
        var import = new Button { Text = "导入配置…", AutoSize = true };
        export.Click += (_, _) => ExportToFile();
        import.Click += (_, _) => ImportFromFile();
        AddRow("", Flow(path, export, import));
        AddRow("", _fileHint);
        Flush();

        BeginPage("候选");
        BeginBlock(WideNoteWrap, "候选");
        AddRow("每页候选数", _pageSize);
        AddRow("翻页键", _pageKeys);
        AddRow("候选窗位置", _candidatePlacement);
        AddRow("", Note("跟光标时，浏览器、Electron 这类不建系统光标的程序改从无障碍接口取位置；两处都取不到才退回鼠标。"));
        Flush();

        BeginPage("词序");
        BeginBlock(WideNoteWrap, "五笔词序");
        _wubiOrders = new WordOrderPanel(CandidateSource.Wubi, _candidateLookup);
        AddRow("规则", _wubiOrders);
        AddRow("", Note(
            "填一个五笔编码，下面列出它当前的候选；选中一项用上移、下移调次序，调好的次序就是这条编码的规则。"
            + "编码敲满时它名下的词整组提到最前，组内按登记的次序排；编码没敲满时只在原本占的席位里换位，常用字先出、生僻字垫底、图标最后、简码先出不变。"
            + $"没登记规则的编码照词库原本的次序出。最多 {WordOrder.Max} 条，每条 {WordOrder.MaxWords} 个词。"));
        Flush();

        BeginBlock(WideNoteWrap, "拼音词序");
        _pinyinOrders = new WordOrderPanel(CandidateSource.Pinyin, _candidateLookup) { Enabled = _hasPinyin };
        AddRow("规则", _pinyinOrders);
        AddRow("", Note(_hasPinyin
            ? "拼音这一套和五笔那一套各记各的：同一个编码两边分开排，改一边不动另一边。"
            + "填一个拼音编码，例如 gui，把想要的词上移到顶，敲满这个码时它就排第一；编码没敲满时照词库原本的次序（常用字先出、生僻字垫底、图标最后）出，码正好敲满的那一组先出，其余按词频，调过的只在原本占的席位里换位。"
            + $"最多 {WordOrder.Max} 条，每条 {WordOrder.MaxWords} 个词。"
            : "没有可用的拼音词库，这一套暂不可用。"));
        Flush();

        BeginPage("按程序定档");
        BeginBlock(BlockNoteWrap, "按程序定档");
        AddRow("规则表", _rules);
        AddRow("", ForegroundRow(lastForegroundExe));
        AddRow("", Note(
            "表内的程序获得焦点时先切到它那一档，离开时还回原来那档；在其中手动切过档位则以手动那次为准。"
            + "中文档只把中文模式打开，码表档仍旧用当前那一档。"
            + "勾选「整窗放行」的行不参与切档：该程序在前台时键盘钩子不介入任何按键，切换快捷键全部交还给它。"
            + $"程序名只认文件名，最多 {WindowRule.Max} 条；选中一行点「删除一行」，按 Del 也一样。"));
        Flush();

        _micButton.Click += (_, _) => StartMicTest();
        _micTimer.Tick += (_, _) => TickMicTest();
        _voiceApiKey.TextChanged += (_, _) => RefreshVoiceGate();
        BeginPage("语音");
        BeginBlock(BlockNoteWrap, "语音输入");
        AddRow("", _voiceEnabled);
        AddRow("", _voiceGateHint);
        AddRow("触发键", KeyPanel(_voiceKey));
        AddRow("触发方式", Flow(_voiceHold, _voiceToggle));
        AddRow("出字方式", Flow(_voiceWhole, _voiceLive));
        AddRow("语义顺滑", _voiceSmooth);
        AddRow("麦克风", Flow(_micButton, _micMeter));
        AddRow("", _micResult);
        AddRow("", Note(
            "触发键可以是任意单键或组合键，单按 Ctrl、Alt、Shift 记成「单敲」；启用后这个键归语音用，打字时不再输入它。"
            + "按住说话档下，单敲修饰键是按住它说话、松开结束，期间按了别的键照常组成组合键并取消这次录音；其余触发键是按下开始、松开结束。"
            + "按一下开始档是每按一次切换。录音途中按 Esc 取消。"));

        BeginBlock(BlockNoteWrap, "豆包语音识别");
        AddRow("API Key", _voiceApiKey);
        AddRow("资源 ID", _voiceResource);
        AddRow("", Note(
            "语音识别由豆包（火山引擎）云端完成：说话时麦克风录下的音频会发给豆包语音服务并返回文字。"
            + $"API Key 由每个人用自己的豆包语音账号申请，只保存在本机 {VoiceCredential.FilePath}，不写进配置、不随导出配置带走。"));
        AddRow("", Note(
            $"资源 ID 默认 {AppSettings.DefaultVoiceResourceId}（豆包流式语音识别 2.0 小时版）；开了并发版就填 volc.seedasr.sauc.concurrent。"));
        Flush();

        _translatePage = BeginPage("翻译");
        BeginBlock(BlockNoteWrap, "翻译");
        AddRow("", _translateEnabled);
        AddRow("截图翻译", KeyPanel(_translateShotKey));
        AddRow("翻译窗口", KeyPanel(_translateWindowKey));
        AddRow("翻译语言", _translateTarget);
        AddRow("截图翻译字号", Flow(_translateFontPt, new Label
        {
            Text = $"pt（{TranslateLayout.MinOverlayFontPt}–{TranslateLayout.MaxOverlayFontPt}，默认 {TranslateLayout.DefaultOverlayFontPt}）",
            AutoSize = true,
            ForeColor = HintColor,
            Margin = new Padding(2, 4, 0, 0),
        }));
        AddRow("", Note(
            $"截图翻译：按下快捷键后屏幕定格，拖动鼠标框选一块区域，整张截图交给豆包视觉大模型识别，等待期间选区先原地清空成截图背景色并显示旋转等待图案，停留稍久的阶段会在下方显示一行状态（已发送、等待豆包响应；已响应、正在接收译文及已收到字数），转瞬即逝的阶段不显示，译完后在同一位置一次性换成译文；整次框选作为一个文字块，以「截图翻译字号」为最大字号（默认 {TranslateLayout.DefaultOverlayFontPt}pt，可设 {TranslateLayout.MinOverlayFontPt}–{TranslateLayout.MaxOverlayFontPt}pt），按实际折行自动选能完整放进选区且不超过上限的最大整数字号，最小缩到 {TranslateLayout.MinOverlayFontPt}pt，{TranslateLayout.MinOverlayFontPt}pt 仍放不下才出现滚动条；译文块右上角有复制、关闭两个图标，点复制图标或按 Ctrl+C 复制译文，点关闭图标、按 Esc、右键或点选区外空白处关闭；翻译失败或没认出可翻文字时，原因直接显示在这一块里。"
            + "翻译窗口：按下快捷键弹出小窗，输入或粘贴文字，译成所选语言。"
            + "两个快捷键都要带 Ctrl / Alt / Shift，启用后归翻译用，打字时不再输入它们；跟别的快捷键撞了保存时会提示。"
            + "翻译语言选「自动」时，中文译成英文、其他语言译成中文。"));

        BeginBlock(BlockNoteWrap, "豆包翻译");
        AddRow("API Key", _translateApiKey);
        AddRow("", Note(
            "翻译由豆包（火山引擎）方舟多模态大模型在云端完成：截图翻译会把框选的截图整张发给豆包视觉大模型换回译文，翻译窗口会把要翻译的文字发给豆包。"
            + $"API Key 由每个人用自己的火山引擎（火山方舟）账号申请（需开通 {TranslateProtocol.VisionModel} 和 {TranslateProtocol.TextModel} 模型），只保存在本机 {TranslateCredential.FilePath}，不写进配置、不随导出配置带走。"));
        Flush();

        // 说明和关于不再是独立窗口，收进设置最后两页：只读富文本铺满整页，不进 _pageGrids，窗口大小仍由前六页定。
        var usageView = InfoPages.NewBox(_bodyFont);
        _tabs.TabPages.Add(InfoTab("说明", usageView));
        InfoPages.Fill(usageView, InfoPages.Usage(), _bodyFont, _boldFont);

        var aboutView = InfoPages.NewBox(_bodyFont);
        _tabs.TabPages.Add(InfoTab("关于", aboutView));
        InfoPages.Fill(aboutView, InfoPages.About(), _bodyFont, _boldFont, OnAboutLink);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 10, 0, 0),
        };
        var restore = new Button { Text = "恢复默认", AutoSize = true };
        var ok = new Button { Text = "保存", AutoSize = true };
        var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
        restore.Click += (_, _) => WriteControls(new AppSettings());
        ok.Click += (_, _) => Save();
        buttons.Controls.AddRange([ok, cancel, restore]);

        // 页签在上、保存取消在下：按钮不跟着页面滚，切到哪一页都够得着。
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            BackColor = PanelColor,
            Padding = new Padding(12, 10, 12, 8),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(_tabs, 0, 0);
        root.Controls.Add(buttons, 0, 1);
        Controls.Add(root);
        AcceptButton = ok;
        CancelButton = cancel;

        FillPageKeys();
        FillPlacements();
        FillTranslateTargets();
        _voiceApiKey.Text = apiKey;
        _translateApiKey.Text = translateApiKey;
        WriteControls(Settings);

        // 每页按内容量一次，宽高都取最大的那页：所有页同一个尺寸，切页时窗口不跳、按钮不动。
        var pageW = 0;
        var pageH = 0;
        foreach (var grid in _pageGrids)
        {
            var size = grid.PreferredSize;
            pageW = Math.Max(pageW, size.Width);
            pageH = Math.Max(pageH, size.Height);
        }

        // TabControl 的边框和页签条固定吃掉多少宽高：给一个宽到不折行的尺寸量一次差值。
        _tabs.Size = new Size(1200, 200);
        var chrome = new Size(_tabs.Width - _tabs.DisplayRectangle.Width, _tabs.Height - _tabs.DisplayRectangle.Height);

        // 真正排版后的表格比量出来的 PreferredSize 会多出几个像素（跟着字体走的说明标签），
        // 留一点余量，免得内容正好贴着边冒出一条没用的滚动条。
        const int PageSlack = 12;

        // 装不进工作区就夹住页签区的高度，让页自己滚（TabPage.AutoScroll），窗口别顶出屏幕。
        var cap = Screen.FromControl(this).WorkingArea.Height - 40;
        var pageCap = Math.Max(cap - root.Padding.Vertical - buttons.Margin.Vertical - buttons.PreferredSize.Height - chrome.Height, 120);
        _tabs.Size = new Size(
            pageW + PageSlack + chrome.Width,
            Math.Min(pageH + PageSlack, pageCap) + chrome.Height);

        var wanted = root.PreferredSize;
        AutoSize = false;
        root.AutoSize = false;
        ClientSize = wanted;
    }

    /// <summary>点保存时定稿的那份；对话框没走完就用原值。</summary>
    public AppSettings Settings { get; private set; }

    /// <summary>界面上填的豆包语音 API Key；点保存才算数，单独存文件，不进配置。</summary>
    public string ApiKey => _voiceApiKey.Text.Trim();

    /// <summary>界面上填的豆包翻译 API Key；点保存才算数，单独存文件，不进配置。</summary>
    public string TranslateApiKey => _translateApiKey.Text.Trim();

    private static RadioButton Mode(string label, InputMode mode) =>
        new() { Text = label, AutoSize = true, Tag = mode };

    private static ComboBox Picker() => new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        AutoSize = false,
        Width = 210,
        Anchor = AnchorStyles.Left,
    };

    private Panel ModePanel()
    {
        _modePinyin.Enabled = _hasPinyin;
        _modeMixed.Enabled = _hasPinyin;
        return Flow(_modeEnglish, _modeWubi, _modePinyin, _modeMixed);
    }

    private Panel PunctPanel() => Flow(_punctChinese, _punctEnglish);

    private Panel KeyPanel(KeyBox box)
    {
        var clear = new Button { Text = "不绑定", AutoSize = true, Margin = new Padding(6, 0, 0, 0) };
        clear.Click += (_, _) => box.Binding = KeyBinding.None;
        return Flow(box, clear);
    }

    /// <summary>取打开设置之前的前台程序名：读不到就不给填，免得往表里塞一条空项。</summary>
    private Panel ForegroundRow(string? exe)
    {
        var hint = new Label
        {
            Text = exe is { Length: > 0 } ? $"打开设置前的前台程序：{exe}" : "打开设置前的前台程序：未读到",
            AutoSize = true,
            ForeColor = HintColor,
            Margin = new Padding(0, 4, 8, 0),
        };
        var fill = new Button { Text = "填成一条规则", AutoSize = true, Enabled = exe is { Length: > 0 } };
        fill.Click += (_, _) => AppendRule(new WindowRule(exe!, WindowMode.English));
        var blank = new Button { Text = "添加一行", AutoSize = true };
        blank.Click += (_, _) => AppendRule(new WindowRule("", WindowMode.English));
        _ruleDelete.Click += (_, _) => RemoveCurrentRule();
        // 空表或光标不在任何一行上时删除无从下手，按钮就别亮着。
        _rules.CurrentCellChanged += (_, _) => SyncRuleDelete();
        _rules.RowsRemoved += (_, _) => SyncRuleDelete();
        SyncRuleDelete();
        return Flow(hint, fill, blank, _ruleDelete);
    }

    /// <summary>点「测试麦克风」：开麦录三秒，电平条跟着音量走，到点自动收尾并给出结论。</summary>
    private void StartMicTest()
    {
        if (_micTest is not null)
        {
            return;
        }

        var test = new MicrophoneTest();
        try
        {
            test.Start();
        }
        catch (MicrophoneException ex)
        {
            test.Dispose();
            VoiceLog.Write($"麦克风测试：打不开：{ex.Message}");
            _micMeter.Level = 0;
            ShowMicResult(ex.Message, false);
            return;
        }

        VoiceLog.Write("麦克风测试：开始");
        _micTest = test;
        _micDeadline = Environment.TickCount64 + MicrophoneTest.DurationMilliseconds;
        _micButton.Enabled = false;
        _micMeter.Level = 0;
        ShowMicResult("正在听，请说句话…", null);
        _micTimer.Start();
    }

    private void TickMicTest()
    {
        if (_micTest is null)
        {
            _micTimer.Stop();
            return;
        }

        _micMeter.Level = _micTest.Level;
        if (Environment.TickCount64 >= _micDeadline)
        {
            FinishMicTest();
        }
    }

    private void FinishMicTest()
    {
        _micTimer.Stop();
        var test = _micTest;
        if (test is null)
        {
            return;
        }

        _micTest = null;
        var result = test.Finish();
        VoiceLog.Write($"麦克风测试：{result.Message}（{result.Detail}）");
        _micMeter.Level = 0;
        _micButton.Enabled = true;
        ShowMicResult(result.Message, result.Heard);
    }

    private void ShowMicResult(string text, bool? heard)
    {
        _micResult.ForeColor = heard switch
        {
            true => OkColor,
            false => ErrorColor,
            _ => HintColor,
        };
        _micResult.Text = text;
    }

    private void SyncRuleDelete() => _ruleDelete.Enabled = _rules.CurrentRow is not null;

    /// <summary>删掉光标所在的那一行，光标跟着落到隔壁那一行；表格空了才没有光标。</summary>
    private void RemoveCurrentRule()
    {
        var index = _rules.CurrentRow?.Index ?? -1;
        if (index < 0)
        {
            return;
        }

        CommitEdit();
        _rules.Rows.RemoveAt(index);
        if (_rules.Rows.Count > 0)
        {
            // RemoveAt 会把光标一起抹掉，不补回去的话剩一行也显示成「无可删除」。
            var at = Math.Min(index, _rules.Rows.Count - 1);
            _rules.CurrentCell = _rules.Rows[at].Cells[0];
        }

        SyncRuleDelete();
    }

    /// <summary>新行加在表尾并把光标停在程序名上，接着就能敲。</summary>
    private void AppendRule(WindowRule rule)
    {
        CommitEdit();
        var index = _rules.Rows.Add(rule.Name, rule.Mode.Display(), rule.PassThrough);
        // 程序化填表不会触发 CellValueChanged，勾了放行的行要自己补刷一次灰度。
        LockModeCell(_rules.Rows[index]);
        _rules.CurrentCell = _rules.Rows[index].Cells[0];
        _rules.BeginEdit(true);
    }

    /// <summary>正在录入的那一格要先落定，否则读表读到的是改之前的值。</summary>
    private void CommitEdit()
    {
        if (_rules.IsCurrentCellInEditMode)
        {
            _rules.EndEdit();
        }
    }

    /// <summary>把表里的行收成规则，空名的行丢掉。</summary>
    private List<WindowRule> ReadRules()
    {
        CommitEdit();
        var rules = new List<WindowRule>();
        foreach (DataGridViewRow row in _rules.Rows)
        {
            var name = row.Cells[0].Value?.ToString()?.Trim();
            if (name is { Length: > 0 })
            {
                rules.Add(new WindowRule(name, WindowModeInfo.FromDisplay(row.Cells[1].Value?.ToString()), row.Cells[2].Value is true));
            }
        }

        return rules;
    }

    private void WriteRules(IEnumerable<WindowRule> rules)
    {
        CommitEdit();
        _rules.Rows.Clear();
        foreach (var rule in rules)
        {
            _rules.Rows.Add(rule.Name, rule.Mode.Display(), rule.PassThrough);
        }

        // 灰不灰不能指望程序化填表时那一下 CellValueChanged，自己对着勾过的行再刷一遍。
        foreach (DataGridViewRow row in _rules.Rows)
        {
            LockModeCell(row);
        }
    }

    private static Panel Flow(params Control[] controls)
    {
        var panel = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0),
        };
        panel.Controls.AddRange(controls);
        return panel;
    }

    private Label Note(string text) => new()
    {
        Text = text,
        AutoSize = true,
        // 说明文字会越写越长，不封顶的话整张窗口跟着往宽里撑，比屏幕还宽。
        MaximumSize = new Size(_noteWrap, 0),
        ForeColor = HintColor,
        Margin = new Padding(0, 2, 0, 6),
    };

    /// <summary>
    /// 开一块区域：标题走加粗蓝字，之后的 <see cref="AddRow"/> 都往这块里加，
    /// 说明文字按 <paramref name="noteWrap"/> 折行。攒到 <see cref="Flush"/> 一起摆到外层。
    /// </summary>
    private void BeginBlock(int noteWrap, string title)
    {
        _noteWrap = noteWrap;
        _grid = BlockPanel();
        _row = 0;
        AddRow("", new Label
        {
            Text = title,
            AutoSize = true,
            Font = _boldFont,
            ForeColor = TitleColor,
            Margin = new Padding(0, 10, 0, 2),
        });
        _pending.Add(_grid);
    }

    /// <summary>开一个分页：之后的 <see cref="BeginBlock"/> / <see cref="Flush"/> 都排进这一页。</summary>
    private TabPage BeginPage(string title)
    {
        var page = new TabPage(title)
        {
            BackColor = PanelColor,
            UseVisualStyleBackColor = false,
            AutoScroll = true,
        };
        _outer = PageGrid();
        page.Controls.Add(_outer);
        _tabs.TabPages.Add(page);
        _pageGrids.Add(_outer);
        _pending.Clear();
        return page;
    }

    /// <summary>只读页（说明、关于）：整页一个富文本框，跟着页签大小走，不算进设置页的尺寸测量。</summary>
    private static TabPage InfoTab(string title, RichTextBox view)
    {
        var page = new TabPage(title)
        {
            BackColor = PanelColor,
            UseVisualStyleBackColor = false,
            Padding = new Padding(12, 10, 12, 8),
        };
        page.Controls.Add(view);
        return page;
    }

    /// <summary>「关于」页里的两条链接：版本号后面那条查更新，另一条开项目主页。</summary>
    private void OnAboutLink(string label)
    {
        if (label == UpdateFlow.CheckLabel)
        {
            _ = UpdateFlow.RunAsync(this, label);
        }
        else
        {
            UpdateFlow.OpenInBrowser(this, InfoPages.HomeUrl, InfoPages.HomeLabel);
        }
    }

    /// <summary>把攒下的块并排摆到外层一行；只攒了一块就让它跨两列。</summary>
    private void Flush()
    {
        var row = NewOuterRow();
        for (var i = 0; i < _pending.Count; i++)
        {
            _outer.Controls.Add(_pending[i], i, row);
        }

        if (_pending.Count == 1)
        {
            _outer.SetColumnSpan(_pending[0], 2);
        }

        _pending.Clear();
    }

    private int NewOuterRow()
    {
        var index = _outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _outer.RowCount = _outer.RowStyles.Count;
        return index;
    }

    /// <summary>一行两列：左边标签、右边控件；标签留空就是整行说明。</summary>
    private void AddRow(string label, Control control)
    {
        if (label.Length > 0)
        {
            Place(new Label
            {
                Text = label,
                AutoSize = true,
                Margin = new Padding(0, 4, 12, 0),
            }, 0, _row);
        }

        if (label.Length > 0)
        {
            control.Margin = new Padding(0, 2, 0, 2);
        }

        Place(control, label.Length > 0 ? 1 : 0, _row);
        if (label.Length == 0)
        {
            _grid.SetColumnSpan(control, 2);
        }

        _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _row++;
        _grid.RowCount = _row;
    }

    private void Place(Control control, int column, int row) => _grid.Controls.Add(control, column, row);

    private void FillPageKeys()
    {
        foreach (var value in Enum.GetValues<PageKeySet>())
        {
            _pageKeys.Items.Add(new Option(value.Display(), value));
        }
    }

    private void FillPlacements()
    {
        foreach (var value in Enum.GetValues<CandidatePlacement>())
        {
            _candidatePlacement.Items.Add(new Option(value.Display(), value));
        }

        _placement.Items.Add(new Option("屏幕正中", PanelPlacement.Center));
        _placement.Items.Add(new Option("贴着光标", PanelPlacement.Caret));
    }

    private void FillTranslateTargets()
    {
        _translateTarget.Items.Add(new LangOption("自动（中文→英文，其他→中文）", TranslateProtocol.AutoTarget));
        foreach (var language in TranslateProtocol.Languages)
        {
            _translateTarget.Items.Add(new LangOption(language.Name, language.Code));
        }
    }

    private void SelectTarget(string target)
    {
        var normalized = TranslateProtocol.NormalizeTarget(target);
        _translateTarget.SelectedIndex = 0;
        for (var i = 0; i < _translateTarget.Items.Count; i++)
        {
            if (((LangOption)_translateTarget.Items[i]!).Value == normalized)
            {
                _translateTarget.SelectedIndex = i;
                return;
            }
        }
    }

    /// <summary>把一份配置铺到控件上，恢复默认走的就是它。</summary>
    private void WriteControls(AppSettings settings)
    {
        Settings = settings;
        var mode = settings.StartupMode;
        if (!_hasPinyin && mode is InputMode.Pinyin or InputMode.Mixed)
        {
            mode = InputMode.Wubi;
        }

        foreach (var radio in new[] { _modeEnglish, _modeWubi, _modePinyin, _modeMixed })
        {
            radio.Checked = (InputMode)radio.Tag! == mode;
        }

        _punctChinese.Checked = settings.ChinesePunctuation;
        _punctEnglish.Checked = !settings.ChinesePunctuation;
        _commitCode.Checked = settings.EnglishToggleCommitsCode;
        _englishKey.Binding = settings.EnglishToggle;
        _punctKey.Binding = settings.PunctuationToggle;
        _enableKey.Binding = settings.EnabledToggle;
        _voiceEnabled.Checked = settings.VoiceEnabled;
        _voiceKey.Binding = settings.VoiceTrigger;
        _voiceHold.Checked = settings.VoiceTriggerMode == VoiceTriggerMode.Hold;
        _voiceToggle.Checked = settings.VoiceTriggerMode == VoiceTriggerMode.Toggle;
        _voiceWhole.Checked = settings.VoiceOutputMode == VoiceOutputMode.Whole;
        _voiceLive.Checked = settings.VoiceOutputMode == VoiceOutputMode.Live;
        _voiceSmooth.Checked = settings.VoiceSmooth;
        _voiceResource.Text = settings.VoiceResourceId;
        _translateEnabled.Checked = settings.TranslateEnabled;
        _translateShotKey.Binding = settings.TranslateScreenshotKey;
        _translateWindowKey.Binding = settings.TranslateWindowKey;
        SelectTarget(settings.TranslateTarget);
        _translateFontPt.Value = TranslateLayout.ClampOverlayFontPt(settings.TranslateOverlayFontPt);
        _pageSize.Value = settings.PageSize;
        Select(_pageKeys, settings.PageKeys);
        Select(_candidatePlacement, settings.CandidatePlacement);
        Select(_placement, settings.SymbolPanelPlacement);
        _trayDouble.Checked = settings.TrayDoubleClickOpensSymbols;
        WriteRules(settings.WindowRules);
        _wubiOrders.Load(settings.WordOrders);
        _pinyinOrders.Load(settings.PinyinWordOrders);
        RefreshVoiceGate();
    }

    /// <summary>
    /// 没有麦克风或没填 API Key 时「启用语音输入」不能勾：去掉勾、置灰，下面写明缺什么。
    /// API Key 边填边判，填上之后马上可以勾选。
    /// </summary>
    private void RefreshVoiceGate()
    {
        var reason = VoiceAvailability.BlockReason(_hasMicrophone, _voiceApiKey.Text);
        var blocked = reason.Length > 0;
        if (blocked)
        {
            _voiceEnabled.Checked = false;
        }

        _voiceEnabled.Enabled = !blocked;
        _voiceGateHint.Text = blocked ? $"{reason}，无法启用语音输入。" : "";
        _voiceGateHint.Visible = blocked;
    }

    private static void Select(ComboBox box, Enum value)
    {
        for (var i = 0; i < box.Items.Count; i++)
        {
            if (Equals(((Option)box.Items[i]!).Value, value))
            {
                box.SelectedIndex = i;
                return;
            }
        }

        box.SelectedIndex = -1;
    }

    /// <summary>导的是界面上这一份：没点保存的改动也一起带走，换电脑时不用先存一遍。</summary>
    private void ExportToFile()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "导出配置",
            Filter = "Bob 五笔配置 (*.json)|*.json",
            FileName = "bobime-settings.json",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            ReadDraft().Save(dialog.FileName);
            _fileHint.Text = $"已导出到 {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(
                this,
                $"配置没能写入 {dialog.FileName}：{ex.Message}",
                Text,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    /// <summary>导入只把值铺到界面上，点「保存」才落到设置文件；直接取消就什么也不改。</summary>
    private void ImportFromFile()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "导入配置",
            Filter = "Bob 五笔配置 (*.json)|*.json",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        if (!AppSettings.TryLoadFrom(dialog.FileName, out var loaded))
        {
            MessageBox.Show(
                this,
                $"「{Path.GetFileName(dialog.FileName)}」读不进去，或者不是 Bob 五笔的配置文件。",
                Text,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        WriteControls(loaded);
        _fileHint.Text = $"已导入「{Path.GetFileName(dialog.FileName)}」，点「保存」后生效。";
    }

    private void Save()
    {
        var draft = ReadDraft();
        var conflict = draft.FindToggleConflict();
        if (conflict is not null)
        {
            MessageBox.Show(
                $"「{conflict.Value.First}」和「{conflict.Value.Second}」绑到了同一个键，请先改掉一个。",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var duplicated = WindowRule.Duplicates(ReadRules());
        if (duplicated.Count > 0)
        {
            MessageBox.Show(
                $"「{string.Join("」「", duplicated.Select(r => r.Name))}」在规则表里登记了两次，请去掉一条再保存。",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (draft.TranslateEnabled && TranslateApiKey.Length == 0)
        {
            MessageBox.Show(
                "「启用翻译」已经勾上，但还没填豆包翻译（火山方舟）的 API Key。请先填上，再点保存。",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            if (_translatePage is not null)
            {
                _tabs.SelectedTab = _translatePage;
            }

            _translateApiKey.Focus();
            return;
        }

        Settings = draft;
        DialogResult = DialogResult.OK;
    }

    private AppSettings ReadDraft()
    {
        var draft = Settings.Clone();
        draft.StartupMode = (InputMode)new[] { _modeEnglish, _modeWubi, _modePinyin, _modeMixed }
            .First(r => r.Checked).Tag!;
        draft.ChinesePunctuation = _punctChinese.Checked;
        draft.EnglishToggleCommitsCode = _commitCode.Checked;
        draft.EnglishToggle = _englishKey.Binding;
        draft.PunctuationToggle = _punctKey.Binding;
        draft.EnabledToggle = _enableKey.Binding;
        draft.VoiceEnabled = _voiceEnabled.Checked;
        draft.VoiceTrigger = _voiceKey.Binding;
        draft.VoiceTriggerMode = _voiceHold.Checked ? VoiceTriggerMode.Hold : VoiceTriggerMode.Toggle;
        draft.VoiceOutputMode = _voiceWhole.Checked ? VoiceOutputMode.Whole : VoiceOutputMode.Live;
        draft.VoiceSmooth = _voiceSmooth.Checked;
        draft.VoiceResourceId = _voiceResource.Text.Trim();
        draft.TranslateEnabled = _translateEnabled.Checked;
        draft.TranslateScreenshotKey = _translateShotKey.Binding;
        draft.TranslateWindowKey = _translateWindowKey.Binding;
        draft.TranslateTarget = (_translateTarget.SelectedItem as LangOption)?.Value ?? TranslateProtocol.AutoTarget;
        draft.TranslateOverlayFontPt = (int)_translateFontPt.Value;
        draft.PageSize = (int)_pageSize.Value;
        draft.PageKeys = (PageKeySet)((Option)_pageKeys.SelectedItem!).Value;
        draft.CandidatePlacement = (CandidatePlacement)((Option)_candidatePlacement.SelectedItem!).Value;
        draft.SymbolPanelPlacement = (PanelPlacement)((Option)_placement.SelectedItem!).Value;
        draft.TrayDoubleClickOpensSymbols = _trayDouble.Checked;
        draft.WindowRules = ReadRules();
        draft.WordOrders = [.. _wubiOrders.Rules];
        draft.PinyinWordOrders = [.. _pinyinOrders.Rules];
        return draft.Normalized();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _micTimer.Stop();
            _micTimer.Dispose();
            _micTest?.Dispose();
            _bodyFont.Dispose();
            _boldFont.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>下拉框的一项：显示用 <see cref="Text"/>，取值用 <see cref="Value"/>。</summary>
    private sealed record Option(string Text, Enum Value)
    {
        public override string ToString() => Text;
    }

    /// <summary>翻译语言下拉框的一项：显示名字，取值是语言代码（或 auto）。</summary>
    private sealed record LangOption(string Text, string Value)
    {
        public override string ToString() => Text;
    }

    /// <summary>
    /// 按键录入框：按下组合键当场记下；单按一个修饰键要等它抬起，
    /// 中间碰过别的键就不算单敲，跟钩子里那套判定一致。
    /// 语音触发键那个框打开 <c>anyKey</c>，F2、K 这类不带修饰键的单键也能记。
    /// </summary>
    private sealed class KeyBox : TextBox
    {
        private const int WmKeyDown = 0x0100;
        private const int WmKeyUp = 0x0101;
        private const int WmSysKeyDown = 0x0104;
        private const int WmSysKeyUp = 0x0105;

        private readonly bool _anyKey;
        private readonly HashSet<uint> _heldModifiers = [];
        private KeyBinding _binding = KeyBinding.None;
        private uint _pending;
        private bool _chord;
        private uint _messageModifier;

        public KeyBox(bool anyKey = false)
        {
            _anyKey = anyKey;
            ReadOnly = true;
            TabStop = false;
            Width = 170;
            BackColor = Color.White;
            PreviewKeyDown += (_, e) => e.IsInputKey = true;
            Enter += (_, _) =>
            {
                ResetCapture();
                Text = "请按键…（Esc 取消）";
            };
            Leave += (_, _) =>
            {
                ResetCapture();
                RefreshText();
            };
            KeyDown += OnBoxKeyDown;
            KeyUp += OnBoxKeyUp;
        }

        /// <summary>设计器不参与序列化，这个属性只给代码用。</summary>
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(
            System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public KeyBinding Binding
        {
            get => _binding;
            set
            {
                _binding = value;
                ResetCapture();
                RefreshText();
            }
        }

        // WinForms 的按键事件对修饰键只报通用的 VK_SHIFT/VK_CONTROL/VK_MENU（0x10/0x11/0x12），
        // 分不出左右，所以趁原始消息还在手边先解出具体是哪一个（0xA0–0xA5）交给下面的事件处理。
        protected override void WndProc(ref Message m)
        {
            _messageModifier = m.Msg is WmKeyDown or WmKeyUp or WmSysKeyDown or WmSysKeyUp
                ? KeyBinding.ModifierVkOf((uint)m.WParam, m.LParam)
                : 0;
            base.WndProc(ref m);
            _messageModifier = 0;
        }

        private void ResetCapture()
        {
            _pending = 0;
            _chord = false;
            _heldModifiers.Clear();
        }

        private void RefreshText() => Text = _binding.Display;

        private void OnBoxKeyDown(object? sender, KeyEventArgs e)
        {
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Escape)
            {
                ResetCapture();
                RefreshText();
                return;
            }

            if (_messageModifier != 0)
            {
                // 按着修饰键连发不算新的一下；还没抬又按下另一个修饰键，这是在起组合键，单敲作废。
                _heldModifiers.Add(_messageModifier);
                if (_pending == 0 && !_chord)
                {
                    _pending = _messageModifier;
                }
                else if (_pending != _messageModifier && _pending != 0)
                {
                    _chord = true;
                    _pending = 0;
                }

                return;
            }

            _pending = 0;
            _chord = false;
            if (KeyBinding.FromKeyData(e.KeyData) is { } combo)
            {
                Binding = combo;
                return;
            }

            if (_anyKey)
            {
                // 语音触发键不限于组合键：F2、K 这类单键也能当触发键。
                Binding = KeyBinding.Combo((uint)e.KeyCode);
                return;
            }

            Text = "要带 Ctrl / Alt / Shift";
        }

        private void OnBoxKeyUp(object? sender, KeyEventArgs e)
        {
            var modifier = _messageModifier;
            if (modifier == 0)
            {
                return;
            }

            _heldModifiers.Remove(modifier);
            if (_heldModifiers.Count == 0)
            {
                _chord = false;
            }

            if (_pending != 0 && modifier == _pending)
            {
                Binding = KeyBinding.TapOf(_pending);
            }
        }
    }

    /// <summary>测试麦克风的电平条：圆角灰槽，蓝色填充跟着音量伸缩，没声音时是空的。</summary>
    private sealed class MicMeter : Control
    {
        private static readonly Color TrackColor = Color.FromArgb(0xE4, 0xE8, 0xEC);

        private float _level;

        public MicMeter()
        {
            DoubleBuffered = true;
            TabStop = false;
            Size = new Size(140, 12);
            Margin = new Padding(10, 11, 0, 0);
        }

        /// <summary>设计器不参与序列化，这个属性只给代码用。</summary>
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(
            System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public float Level
        {
            get => _level;
            set
            {
                var next = Math.Clamp(value, 0f, 1f);
                if (next == _level)
                {
                    return;
                }

                _level = next;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var track = new SolidBrush(TrackColor))
            using (var path = Pill(0, 0, Width - 1, Height - 1))
            {
                g.FillPath(track, path);
            }

            if (_level <= 0)
            {
                return;
            }

            using var fill = new SolidBrush(TitleColor);
            using var fillPath = Pill(0, 0, Math.Max(Height - 1, (Width - 1) * _level), Height - 1);
            g.FillPath(fill, fillPath);
        }

        // 两头半圆的胶囊，和语音浮层的竖条一个画法。
        private static GraphicsPath Pill(float x, float y, float width, float height)
        {
            var r = Math.Min(width, height) / 2f;
            var path = new GraphicsPath();
            path.AddArc(x, y, r * 2, r * 2, 180, 90);
            path.AddArc(x + width - r * 2, y, r * 2, r * 2, 270, 90);
            path.AddArc(x + width - r * 2, y + height - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(x, y + height - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
