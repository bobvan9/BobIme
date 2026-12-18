using System.ComponentModel;
using System.Reflection;

namespace BobIme.Shell;

/// <summary>一行「键名 + 正文」。<paramref name="Link"/> 非空时在正文后面再挂一个可点的链接。</summary>
internal sealed record InfoRow(string Key, string Text, string? Link = null);

internal sealed record InfoSection(string Title, InfoRow[] Rows);

/// <summary>托盘「说明」和「关于」的文本内容。</summary>
internal static class TrayDialogs
{
    /// <summary>「打开主页」这条链接要去的地址，就是这个项目在 GitHub 上的主页。</summary>
    private const string HomeUrl = "https://github.com/bobvan9/BobIme";

    private const string HomeLabel = "打开主页";

    public static void ShowUsage() => Show("Bob 五笔 使用说明", Usage(), new Size(640, 560));

    public static void ShowAbout()
    {
        // 版本号后面那条链接走 UpdateFlow；主页那条只是叫浏览器开一下。自动查更新的气泡在 UpdateNotice 里。
        using var dialog = new TextDialog("关于 Bob 五笔", About(), new Size(540, 260));
        dialog.OnLink = label =>
        {
            if (label == UpdateFlow.CheckLabel)
            {
                _ = UpdateFlow.RunAsync(dialog, label);
            }
            else
            {
                UpdateFlow.OpenInBrowser(dialog, HomeUrl, HomeLabel);
            }
        };
        dialog.ShowDialog();
    }

    private static void Show(string title, InfoSection[] sections, Size clientSize)
    {
        using var dialog = new TextDialog(title, sections, clientSize);
        dialog.ShowDialog();
    }

    private static InfoSection[] About()
    {
        var assembly = typeof(TrayDialogs).Assembly;
        var product = assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "Bob 五笔";
        var author = assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company ?? "Bob";
        var copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright;

        // 源码提交号由 SDK 在生成程序集信息时拼在 InformationalVersion 的 '+' 之后。
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var plus = informational.IndexOf('+');
        var version = plus < 0 ? informational : informational[..plus];
        var commit = plus < 0 ? "" : informational[(plus + 1)..];
        var versionText = commit.Length == 0
            ? version
            : $"{version}　源码 {commit[..Math.Min(7, commit.Length)]}";

        var rows = new List<InfoRow>
        {
            new("名称", product),
            new("版本", versionText, UpdateFlow.CheckLabel),
            new("作者", author),
        };
        if (!string.IsNullOrEmpty(copyright))
        {
            rows.Add(new InfoRow("版权", copyright!));
        }

        rows.Add(new InfoRow("程序目录", AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)));
        rows.Add(new InfoRow("主页", HomeUrl, HomeLabel));

        return [new InfoSection("版本信息", [.. rows])];
    }

    private static InfoSection[] Usage() =>
    [
        new("概述",
        [
            new InfoRow("词库直查", "按编码直接检索词库，不做字根拆分。"),
            new InfoRow("后台常驻", "以全局键盘钩子实现，不注册为系统输入法，输入状态由托盘图标确认。"),
            new InfoRow("联网范围", "打字用的词库、配置、候选全在本地，没有云输入、不上报。联网只有两处：一是知道有没有新版本——启动 30 秒后自动查一次，之后每 12 小时查一次，只读 GitHub 上最新一版的标签，不带任何本机信息；查到新版用托盘气泡提示，点气泡打开下载页，不下载、不自动安装，同一版本只提示一次（系统关闭通知或开启勿扰时气泡可能不显示），「关于」里版本号后面的「检查更新」可随时手动查一次，「打开主页」只是叫浏览器打开项目主页，本程序不发请求。二是语音输入（默认关闭）——在设置里启用并填好自己申请的豆包语音 API Key 后，说话时的音频会发给豆包（火山引擎）云端语音识别服务换回文字；不启用就一个字节也不发。"),
        ]),
        new("模式与开关",
        [
            new InfoRow("启用/停用", "默认 Ctrl+空格，也可点托盘菜单的「启用输入法」切换。停用状态下所有按键原样交给当前程序，但这个热键本身仍旧有效。"),
            new InfoRow("切换中/英", "默认单敲左 Shift，等同于在托盘菜单的「英文输入」与中文档位之间来回，圆点同步。按住 Shift 输入大写字母、Ctrl+Shift 切换键盘布局均不触发，右 Shift 无效。"),
            new InfoRow("切换标点档", "默认 Ctrl+.，只在中文输入模式下生效；切标点档不动当前编码。"),
            new InfoRow("以上三个键", "都是设置界面里的默认值，可以各自改成别的组合键或单敲，也能不绑定。"),
            new InfoRow("托盘菜单", "自上而下：符号输入；启用输入法；语音输入；英文标点 / 中文标点；英文输入 / 五笔输入 / 拼音输入 / 混合输入；设置、说明、关于、退出。「启用输入法」打勾表示当前启用，点一下切换；「语音输入」打勾表示语音输入开着，点一下切换，和设置里的「启用语音输入」是同一个开关，改了立刻生效并写回配置；两组档位各选其一，选中项前为实心圆点。切换输入档会清除当前编码并启用输入法；未加载拼音码表时后两项不可选。"),
            new InfoRow("托盘图标", "蓝底「五」为中文模式，琥珀底「A」为英文模式，停用时为灰色「五」并标注「已停用」。"),
        ]),
        new("设置",
        [
            new InfoRow("打开", "托盘菜单「设置…」。界面里改的是那份配置的副本，点「保存」才回写文件；「取消」或直接关窗口就丢掉。"),
            new InfoRow("分页", "窗口分五页：常规、候选、词序、按程序定档、语音。切页不动已改的内容；底部的「保存」「取消」「恢复默认」对整份配置生效。"),
            new InfoRow("常规", "「启动档位」：输入档和标点档各选其一，只决定下次启动时的初始状态（当前档位随时能在托盘菜单里切），另有一条切换为英文时原中文编码直接上屏。「快捷键」：三个录入框，在框里按下组合键当场记下，单按 Ctrl、Alt、Shift 记成「单敲」（左右分开记，如「右 Alt 单敲」），Esc 取消，「不绑定」清空；两个功能绑到同一个键时保存会提示，不让保存。「符号面板」：出现位置可选屏幕正中或贴着光标，勾上后双击托盘图标直接打开面板。「配置文件」：显示设置文件路径，放「导出配置…」「导入配置…」两个按钮。"),
            new InfoRow("候选", "每页候选数 3–9（选词靠 1–9 数字键，所以到 9 封顶）；翻页键可选 [ ]、- =、PageUp/PageDown、← →；候选窗位置可选跟随输入光标、跟随鼠标、桌面右下角。"),
            new InfoRow("词序", "五笔、拼音各一块：填一个编码，下面列出它当前的候选，选中一项用上移、下移定次序，调好的次序就是该编码的一条规则（最多 32 条、每条 30 个词）。规则只调整同一编码内候选的先后，简码先出与拼音词频不受影响；没排进去的词照词库原本的次序排在后面。保存后当场生效。"),
            new InfoRow("语音", "「语音输入」管开关、触发键、触发方式、出字方式、语义顺滑和测试麦克风；「豆包语音识别」填 API Key 和资源 ID。API Key 单独存在本机文件里，不进配置、不随导出配置带走，「恢复默认」「导入配置」也不动它。详见下面「语音输入」一节。"),
            new InfoRow("按程序定档", "一张规则表，三列：程序名、档位（英文档 / 中文档）、整窗放行。程序名只认文件名，不区分大小写，wow、Wow.exe、完整路径视为同一个，最多 32 条。表内程序获得焦点时切至该行档位，失去焦点时还原；中文档只开启中文模式，码表档沿用当前档位。勾选整窗放行的行不参与切档：该程序在前台时键盘钩子不介入任何按键，切换快捷键全部交还给它。增行用「添加一行」或「填成一条规则」（取打开设置之前位于前台的程序），删行用「删除一行」，选中一行按 Del 也一样。同一程序重复登记时保存会提示。本程序自身的窗口，以及任务栏、开始菜单、桌面等系统窗口不参与判断。"),
            new InfoRow("配置文件", $@"{AppSettings.FilePath}。文件缺失或内容损坏时整份回默认值，不会启动失败。"),
            new InfoRow("导出配置", "「导出配置…」把界面上这一份另存成一个 json（未保存的改动也一起带走），换机器时用它。"),
            new InfoRow("导入配置", "「导入配置…」选那份 json，值先铺到界面上，点「保存」才生效，「取消」则什么也不改。文件读不进去或不是本程序的配置会提示，不会静默换成默认值。"),
            new InfoRow("恢复默认", "把界面填成默认值，还要点「保存」才落盘。"),
            new InfoRow("设置开着时", "设置窗口位于前台时，全局键盘钩子不介入任何按键；窗口关闭或切至其他程序后恢复。"),
        ]),
        new("语音输入",
        [
            new InfoRow("开启", "设置里勾上「启用语音输入」（或托盘右键「语音输入」打勾，两边是同一个开关），在「豆包语音识别」填自己豆包语音控制台申请的 API Key（默认关闭，不启用不联网）。API Key 只保存在本机，不写进配置、不进安装包、不随导出配置带走；没填 API Key 时打开语音输入会提示去填（设置里勾选保存会拦下，托盘勾开会问要不要打开设置），按触发键也会在浮层上提示。资源 ID 默认 volc.seedasr.sauc.duration（流式语音识别 2.0 小时版），开了并发版就填 volc.seedasr.sauc.concurrent。"),
            new InfoRow("触发键", "任意单键（如 F2、K）或组合键，单按 Ctrl、Alt、Shift 记成「单敲」（左右分开记，如「右 Alt 单敲」）。启用后这个键归语音用，打字时不再输入它；跟其他快捷键撞了保存会提示。"),
            new InfoRow("测试麦克风", "设置 →「语音」页「麦克风」行点「测试麦克风」：录约 3 秒，旁边的电平条跟着音量伸缩，随后显示结论——听到了声音（附峰值 dBFS，麦克风正常）、听到的声音很小、没有听到声音（检查系统里选中的麦克风、输入音量和静音开关），或打不开麦克风的原因（没有找到麦克风 / 被别的程序占着或系统不让用 / 不支持 16 kHz 格式）。不需要填 API Key、不联网。"),
            new InfoRow("触发方式", "按住说话：单敲修饰键是按住它说话、松开结束，期间按别的键照常组成 Ctrl+C 这类组合键并取消这次录音；其余触发键是按下开始、松开结束。按一下开始：每按一次在开始和结束之间切换，按住不放的连发不算再按一下。"),
            new InfoRow("出字方式", "说完后整句出字：松开后把整段录音交给一句话识别，一次拿全文再上屏。边说边出字：录音同时往实时识别接口送，定稿的句子到了就上屏；按住说话档在松手前不上屏，浮层里先显示，松手后一次送出。"),
            new InfoRow("语义顺滑", "勾上后由豆包去掉语气词、停顿词和重复词（对应接口的 enable_ddc，默认不开）。"),
            new InfoRow("取消", "录音途中按 Esc 取消；切走窗口、打开设置、停用输入法或退出程序时，正在进行的那次录音也直接作废。"),
            new InfoRow("浮层", "屏幕中线偏下浮出一条提示：录音时显示红点「正在听…」和一排随音量高低起伏的竖条，边说边出时竖条下方显示正在说的文字；松手后竖条变成一道慢波并显示「正在识别…」，完成后收起；出错时显示原因，几秒后自动收起。不抢焦点、不进任务栏。"),
            new InfoRow("隐私", "说话时的音频会发给豆包（火山引擎）云端语音识别服务换回文字，这是语音功能本身的代价；除此之外不发送任何内容。"),
        ]),
        new("标点",
        [
            new InfoRow("未按 Shift", ", → ，　. → 。　; → ；　` → ·　\\ → 、"),
            new InfoRow("按住 Shift", "< → 《　> → 》　? → ？　: → ：　~ → ～　| → ｜　_ → ——　1 → ！　6 → ……　8 → ×　9 → （　0 → ）"),
            new InfoRow("引号", "' 与 \" 各按一开一合交替，输出 ‘’ 与 “”。"),
            new InfoRow("翻页键位", "归翻页的键不参与标点对照，中文标点档也不把它们换成【】。"),
            new InfoRow("上屏顺序", "编码没挑完时先上屏第一候选再接标点，两次合成一次输出。"),
            new InfoRow("英文标点", "标点键一律原样交给当前程序，由程序自己决定半角还是全角。"),
        ]),
        new("符号面板",
        [
            new InfoRow("打开", "托盘菜单「符号输入」；设置里勾上「托盘图标双击打开符号面板」后，双击托盘图标也能打开。面板按设置里的「出现位置」摆在屏幕正中或贴着光标，自己不抢焦点，正在输入的窗口不会离开前台。"),
            new InfoRow("选字", "点上面的分组标签换类，点符号直接上屏；面板保持打开，可以连着点几个。"),
            new InfoRow("分组", "工程、标点、数学、序号、单位、希腊、拼音、平假名、片假名、箭头、杂项。"),
            new InfoRow("关闭", "点标题栏右侧的 ×。面板不接收键盘，标题栏可以拖动。"),
        ]),
        new("按键",
        [
            new InfoRow("a–z", "输入编码，当前编码显示在候选条上方。"),
            new InfoRow("空格 / 回车", "上屏第一候选。"),
            new InfoRow("1–9", "按序号上屏对应候选，主键盘与小键盘等效；序号取的是当前页。"),
            new InfoRow("翻页键", "默认 [ 往前一页、] 往后一页，设置里可换成 - =、PageUp/PageDown、← →。翻不动时同样吞掉该键，不上屏也不输出这个字符。"),
            new InfoRow("候选窗箭头", "页码右侧的 ◀ ▶ 与翻页键等效，供鼠标点击翻页；该方向已无页可翻时箭头置灰、不响应。翻页只换候选，候选窗位置不动。"),
            new InfoRow("Backspace", "删除最后一位编码。"),
            new InfoRow("Esc", "清除当前编码。"),
            new InfoRow("大写字母", "不作为编码，直接交给当前程序，已输入的编码保持不变。"),
            new InfoRow("其他按键", "未列入标点对照表的按键，先将第一候选上屏，再原样放行该按键，中英文混排的先后顺序因此正确。"),
        ]),
        new("候选规则",
        [
            new InfoRow("分页", "每页候选数在设置里定，默认 9 条、最多 9 条（选词靠 1–9 数字键），一次缓存不少于 100 条，用翻页键或页码右侧的箭头前后翻；混输时五笔候选在前、拼音候选在后，两段以间隔号分隔并以浅灰区分。编码右侧标注当前页码，仅一页时不标。"),
            new InfoRow("自动上屏", "三码以内唯一全码命中时自动上屏；四码需按空格确认。"),
            new InfoRow("名额分配", "混输时五笔候选只出第一页的半页（每页 9 条时 5 个），用光就封顶，之后各页全是拼音；第一页没占满的名额顺延给拼音。"),
            new InfoRow("长编码", "编码超过四位后五笔无候选，仅显示拼音结果。"),
            new InfoRow("同码次序", "同一个编码内的候选次序以词库为准：常用字先出，然后是词组，生僻字（GB2312 之外的字）再往后，不是汉字的图标（emoji 这类）垫最后；段内五笔按词库行序，拼音先出码正好敲满的那一组（打 pi 先给「皮」），其余按词频。设置里的「词序调整」按编码改写这个次序，改写只落在这一份配置里，词库文件不动。"),
            new InfoRow("窗口位置", "按设置里的「候选窗位置」摆放：跟随输入光标（浏览器、Electron 这类不建系统光标的程序改从无障碍接口取光标位置，两处都取不到才退回鼠标）、跟随鼠标（鼠标下方 24 像素）、桌面右下角（任务栏上方）。三种摆法都夹在任务栏之外，被开始菜单这类置顶窗口压住时挪到边上。翻页不重新定位。"),
        ]),
        new("词库",
        [
            new InfoRow("五笔", "极点 86 词库（rime-wubi86-jidian 主表 + 扩展表合并），采用 86 版一级简码布局，共 91462 条。"),
            new InfoRow("拼音", "rime-ice base / 8105 / 41448 合并表，共 395529 条，按词频排序。"),
            new InfoRow("连写", "拼音支持整词连写，例如输入 zhongguo 得到「中国」。"),
            new InfoRow("词条过滤", "码表里挂在编码上的中文标点、带声调字母、日语假名条目一律不加载，所以候选文本本身不带标点；标点半角还是全角，看的是上面「标点」一节的档位。"),
        ]),
        new("使用限制",
        [
            new InfoRow("权限程序", "以管理员权限运行的程序无法接收按键，这是 Windows UIPI 的限制。"),
            new InfoRow("独占全屏", "独占全屏程序无法显示候选窗，改用无边框窗口模式即可。"),
        ]),
    ];
}

/// <summary>只读富文本窗：小标题加粗，键名占据固定一栏，折行对齐到正文栏。Esc 或「关闭」退出。</summary>
internal sealed class TextDialog : Form
{
    // 跟候选窗同一套浅底深字，两个窗口挨着看不刺眼。
    private static readonly Color PanelColor = Color.FromArgb(0xF9, 0xF9, 0xF9);
    private static readonly Color InkColor = Color.FromArgb(0x1F, 0x1F, 0x1F);
    // 小标题用候选窗编码那一档蓝，两个窗口的配色对得上。
    private static readonly Color TitleColor = Color.FromArgb(0x0F, 0x6C, 0xBD);
    private const int KeyColumn = 118;

    private readonly Font _bodyFont = new("Microsoft YaHei UI", 9.75f);
    private readonly Font _boldFont = new("Microsoft YaHei UI", 9.75f, FontStyle.Bold);

    /// <summary>正文里那条链接被点时收到的文字，由调用方按它决定做什么。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<string>? OnLink { get; set; }

    public TextDialog(string title, IReadOnlyList<InfoSection> sections, Size clientSize)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        MinimumSize = new Size(400, 220);
        ClientSize = clientSize;
        BackColor = PanelColor;
        ForeColor = InkColor;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = PanelColor,
            Padding = new Padding(9, 9, 9, 6),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var text = new RichTextBox
        {
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = PanelColor,
            ForeColor = InkColor,
            Font = _bodyFont,
            Dock = DockStyle.Fill,
            TabStop = false,
            DetectUrls = false,
            HideSelection = false,
        };

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Margin = new Padding(0, 6, 0, 0),
        };
        var close = new Button { Text = "关闭", AutoSize = true, DialogResult = DialogResult.OK };
        buttons.Controls.Add(close);

        layout.Controls.Add(text, 0, 0);
        layout.Controls.Add(buttons, 0, 1);
        Controls.Add(layout);

        AcceptButton = close;
        CancelButton = close;

        // 富文本的选区格式要有句柄才生效，填充前先逼它建出来。
        _ = text.Handle;
        Fill(text, sections);
    }

    private void Fill(RichTextBox box, IReadOnlyList<InfoSection> sections)
    {
        // .NET 的 RichTextBox 没有托管的 Links / LinkColor，可点区间自己记账、自己命中测试。
        var links = new List<(int Start, int Length, string Text)>();

        int HitIndex(Point at)
        {
            var caret = box.GetCharIndexFromPosition(at);
            for (var i = 0; i < links.Count; i++)
            {
                if (caret >= links[i].Start && caret < links[i].Start + links[i].Length)
                {
                    return i;
                }
            }

            return -1;
        }

        foreach (var section in sections)
        {
            if (box.TextLength > 0)
            {
                box.SelectionFont = _bodyFont;
                box.AppendText(Environment.NewLine);
            }

            box.SelectionIndent = 0;
            box.SelectionHangingIndent = 0;
            box.SelectionColor = TitleColor;
            box.SelectionFont = _boldFont;
            box.AppendText(section.Title + Environment.NewLine);

            foreach (var row in section.Rows)
            {
                // 折行的第二行落在正文栏，不会去接键名。
                box.SelectionIndent = 0;
                box.SelectionHangingIndent = KeyColumn;
                box.SelectionTabs = [KeyColumn];
                box.SelectionColor = InkColor;
                box.SelectionFont = _boldFont;
                box.AppendText($"{row.Key}\t");
                box.SelectionFont = _bodyFont;
                box.AppendText(row.Text);
                if (row.Link is { } link)
                {
                    // 紧跟正文一个全角空格；颜色先按选区格式刷，下划线交给 Underline。
                    box.AppendText("　");
                    var start = box.TextLength;
                    box.SelectionColor = TitleColor;
                    box.AppendText(link);
                    box.SelectionColor = InkColor;
                    Underline(box, start, link);
                    links.Add((start, link.Length, link));
                }

                box.AppendText(Environment.NewLine);
            }
        }

        box.MouseMove += (_, e) => box.Cursor = HitIndex(e.Location) >= 0 ? Cursors.Hand : Cursors.Default;
        box.MouseClick += (_, e) =>
        {
            var index = HitIndex(e.Location);
            if (index >= 0)
            {
                OnLink?.Invoke(links[index].Text);
            }
        };

        box.Select(0, 0);
        box.ScrollToCaret();
    }

    /// <summary>
    /// .NET 的 RichTextBox 没有托管的下划线口子（改字符属性的 SetCharFormat 是私有的），
    /// 只能把这一小段挑出来用 RTF 重刷一遍。字号不写进 RTF：半磅值是绝对的，写死会把 DPI 缩放带跑，
    /// 控件默认字号跟正文本来就是同一档。颜色得显式给，RTF 段不带上下文颜色。
    /// </summary>
    private static void Underline(RichTextBox box, int start, string text)
    {
        var body = string.Concat(text.Select(RtfChar));
        box.Select(start, text.Length);
        box.SelectedRtf =
            $@"{{\rtf1\ansi\uc1{{\colortbl;\red{TitleColor.R}\green{TitleColor.G}\blue{TitleColor.B};}}\cf1\ul {body}\ul0 }}";

        // 刷完光标落到末尾，后面接换行才不会盖掉刚插入的那一段。
        box.Select(box.TextLength, 0);
    }

    private static string RtfChar(char c) => c switch
    {
        '\\' => @"\\",
        '{' => @"\{",
        '}' => @"\}",
        < '\x80' => c.ToString(),
        _ => $@"\u{(short)c}?",
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _bodyFont.Dispose();
            _boldFont.Dispose();
        }

        base.Dispose(disposing);
    }
}
