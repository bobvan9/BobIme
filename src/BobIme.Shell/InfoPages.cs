using System.Reflection;
using System.Text;
using BobIme.Shell.Translate;

namespace BobIme.Shell;

/// <summary>一行「键名 + 正文」。<paramref name="Link"/> 非空时在正文后面再挂一个可点的链接。</summary>
internal sealed record InfoRow(string Key, string Text, string? Link = null);

internal sealed record InfoSection(string Title, InfoRow[] Rows);

/// <summary>设置页「帮助」「说明」「关于」三页的文本内容，以及把它们排进只读富文本框的那套版式。</summary>
internal static class InfoPages
{
    /// <summary>「打开主页」这条链接要去的地址，就是这个项目在 GitHub 上的主页。</summary>
    public const string HomeUrl = "https://github.com/bobvan9/BobIme";

    public const string HomeLabel = "打开主页";

    // 跟候选窗同一套浅底深字，两个窗口挨着看不刺眼。
    private static readonly Color PanelColor = Color.FromArgb(0xF9, 0xF9, 0xF9);
    private static readonly Color InkColor = Color.FromArgb(0x1F, 0x1F, 0x1F);
    // 小标题用候选窗编码那一档蓝，跟设置页的块标题对得上。
    private static readonly Color TitleColor = Color.FromArgb(0x0F, 0x6C, 0xBD);
    private const int KeyColumn = 118;

    /// <summary>一页用的只读富文本框：铺满页签，底色跟设置页一致。</summary>
    public static RichTextBox NewBox(Font body) => new()
    {
        ReadOnly = true,
        BorderStyle = BorderStyle.None,
        BackColor = PanelColor,
        ForeColor = InkColor,
        Font = body,
        Dock = DockStyle.Fill,
        TabStop = false,
        DetectUrls = false,
        HideSelection = false,
    };

    /// <summary>把条目排进富文本框：小标题加粗，键名占据固定一栏，折行对齐到正文栏；链接被点时把链接文字交给 <paramref name="onLink"/>。</summary>
    public static void Fill(RichTextBox box, IReadOnlyList<InfoSection> sections, Font body, Font bold, Action<string>? onLink = null)
    {
        // 富文本的选区格式要有句柄才生效，填充前先逼它建出来。
        _ = box.Handle;

        // .NET 的 RichTextBox 没有托管的 Links / LinkColor，可点区间自己记账、自己命中测试。
        var links = new List<(int Start, int Length, string Text)>();

        foreach (var section in sections)
        {
            if (box.TextLength > 0)
            {
                box.SelectionFont = body;
                box.AppendText(Environment.NewLine);
            }

            box.SelectionIndent = 0;
            box.SelectionHangingIndent = 0;
            box.SelectionColor = TitleColor;
            box.SelectionFont = bold;
            box.AppendText(section.Title + Environment.NewLine);

            foreach (var row in section.Rows)
            {
                // 折行的第二行落在正文栏，不会去接键名。
                box.SelectionIndent = 0;
                box.SelectionHangingIndent = KeyColumn;
                box.SelectionTabs = [KeyColumn];
                box.SelectionColor = InkColor;
                box.SelectionFont = bold;
                box.AppendText($"{row.Key}\t");
                box.SelectionFont = body;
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

        AttachLinks(box, links, onLink);
        box.Select(0, 0);
        box.ScrollToCaret();
    }

    /// <summary>内嵌的「帮助」页正文（docs/translate-credentials.md）在程序集里的资源名。</summary>
    public const string HelpResourceName = "BobIme.Shell.TranslateCredentials.md";

    /// <summary>内嵌的本机翻译接口说明（docs/translate-api.md）在程序集里的资源名。</summary>
    public const string ApiDocResourceName = "BobIme.Shell.TranslateApi.md";

    /// <summary>「帮助」页的正文：随程序集内嵌的翻译引擎凭据申请教程和本机翻译接口说明，装好的机器上也能看。</summary>
    public static string HelpDocument() =>
        ReadResource(HelpResourceName) + "\n\n" + ReadResource(ApiDocResourceName);

    private static string ReadResource(string name)
    {
        using var stream = typeof(InfoPages).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"内嵌帮助文档缺失：{name}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// 把「帮助」页的受限 Markdown 排进富文本框：<c>#</c>/<c>##</c> 小标题蓝字加粗，<c>###</c> 墨色加粗，
    /// <c>- </c> 项目符号、<c>1. </c> 编号步骤折行对齐到正文，``` 围起来的代码块用等宽字体原样保留缩进，
    /// 段间空行保留，正文里的 http(s) 网址变成可点链接。
    /// </summary>
    public static void FillHelp(RichTextBox box, string markdown, Font body, Font bold, Action<string>? onLink = null)
    {
        _ = box.Handle;
        var links = new List<(int Start, int Length, string Text)>();
        const int BulletIndent = 18;
        const int StepIndent = 28;
        using var mono = new Font("Consolas", body.SizeInPoints);

        void AppendGap()
        {
            if (box.TextLength == 0)
            {
                return;
            }

            box.SelectionIndent = 0;
            box.SelectionHangingIndent = 0;
            box.SelectionColor = InkColor;
            box.SelectionFont = body;
            box.AppendText(Environment.NewLine);
        }

        var gap = false;
        var inCode = false;
        foreach (var raw in markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (inCode)
            {
                if (line.StartsWith("```", StringComparison.Ordinal))
                {
                    inCode = false;
                    gap = true;
                    continue;
                }

                box.SelectionIndent = 0;
                box.SelectionHangingIndent = 0;
                box.SelectionColor = InkColor;
                box.SelectionFont = mono;
                box.AppendText(raw + Environment.NewLine);
                continue;
            }

            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                if (gap)
                {
                    AppendGap();
                }

                gap = false;
                inCode = true;
                continue;
            }

            if (line.Length == 0)
            {
                gap = true;
                continue;
            }

            if (gap && box.TextLength > 0)
            {
                AppendGap();
            }

            gap = false;

            if (line.StartsWith("## ", StringComparison.Ordinal) || line.StartsWith("# ", StringComparison.Ordinal))
            {
                box.SelectionIndent = 0;
                box.SelectionHangingIndent = 0;
                box.SelectionColor = TitleColor;
                box.SelectionFont = bold;
                box.AppendText(line[(line[1] == '#' ? 3 : 2)..] + Environment.NewLine);
                continue;
            }

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                box.SelectionIndent = 0;
                box.SelectionHangingIndent = 0;
                box.SelectionColor = InkColor;
                box.SelectionFont = bold;
                box.AppendText(line[4..] + Environment.NewLine);
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                box.SelectionIndent = 0;
                box.SelectionHangingIndent = BulletIndent;
                box.SelectionTabs = [BulletIndent];
                box.SelectionColor = InkColor;
                box.SelectionFont = bold;
                box.AppendText("•\t");
                box.SelectionFont = body;
                AppendLinkedText(box, line[2..], body, links);
                box.AppendText(Environment.NewLine);
                continue;
            }

            if (TryStepPrefix(line, out var prefix, out var step))
            {
                box.SelectionIndent = 0;
                box.SelectionHangingIndent = StepIndent;
                box.SelectionTabs = [StepIndent];
                box.SelectionColor = InkColor;
                box.SelectionFont = bold;
                box.AppendText(prefix + "\t");
                box.SelectionFont = body;
                AppendLinkedText(box, step, body, links);
                box.AppendText(Environment.NewLine);
                continue;
            }

            box.SelectionIndent = 0;
            box.SelectionHangingIndent = 0;
            box.SelectionColor = InkColor;
            box.SelectionFont = body;
            AppendLinkedText(box, line, body, links);
            box.AppendText(Environment.NewLine);
        }

        AttachLinks(box, links, onLink);
        box.Select(0, 0);
        box.ScrollToCaret();
    }

    /// <summary>编号步骤的前缀（如 <c>1.</c>）拆出来，返回 false 表示不是步骤行。</summary>
    private static bool TryStepPrefix(string line, out string prefix, out string rest)
    {
        var digits = 0;
        while (digits < line.Length && char.IsAsciiDigit(line[digits]))
        {
            digits++;
        }

        if (digits is 0 or > 2 || digits + 1 >= line.Length || line[digits] != '.' || line[digits + 1] != ' ')
        {
            prefix = "";
            rest = "";
            return false;
        }

        prefix = line[..(digits + 1)];
        rest = line[(digits + 2)..];
        return true;
    }

    /// <summary>正文里的 http(s) 网址单独挑出来：蓝字加下划线并记下区间，其余文字原样接上。</summary>
    private static void AppendLinkedText(RichTextBox box, string text, Font body, List<(int Start, int Length, string Text)> links)
    {
        var index = 0;
        while (index < text.Length)
        {
            var start = NextLink(text, index);
            if (start < 0)
            {
                box.AppendText(text[index..]);
                return;
            }

            if (start > index)
            {
                box.AppendText(text[index..start]);
            }

            var end = start;
            while (end < text.Length && text[end] <= '\x7F' && !char.IsWhiteSpace(text[end]) && !"\"'<>()[]{}".Contains(text[end]))
            {
                end++;
            }

            while (end > start && ".,;:!?".Contains(text[end - 1]))
            {
                end--;
            }

            var url = text[start..end];
            var linkStart = box.TextLength;
            box.SelectionColor = TitleColor;
            box.SelectionFont = body;
            box.AppendText(url);
            box.SelectionColor = InkColor;
            Underline(box, linkStart, url);
            links.Add((linkStart, url.Length, url));
            index = end;
        }
    }

    private static int NextLink(string text, int from)
    {
        var https = text.IndexOf("https://", from, StringComparison.OrdinalIgnoreCase);
        var http = text.IndexOf("http://", from, StringComparison.OrdinalIgnoreCase);
        if (https < 0)
        {
            return http;
        }

        return http < 0 ? https : Math.Min(https, http);
    }

    /// <summary>给记下的链接区间挂手型光标和点击回调：<see cref="Fill"/> 与 <see cref="FillHelp"/> 共用同一套命中测试。</summary>
    private static void AttachLinks(RichTextBox box, List<(int Start, int Length, string Text)> links, Action<string>? onLink)
    {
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

        box.MouseMove += (_, e) => box.Cursor = HitIndex(e.Location) >= 0 ? Cursors.Hand : Cursors.Default;
        box.MouseClick += (_, e) =>
        {
            var index = HitIndex(e.Location);
            if (index >= 0)
            {
                onLink?.Invoke(links[index].Text);
            }
        };
    }

    public static InfoSection[] About()
    {
        var assembly = typeof(InfoPages).Assembly;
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

    public static InfoSection[] Usage() =>
    [
        new("概述",
        [
            new InfoRow("词库直查", "按编码直接检索词库，不做字根拆分。"),
            new InfoRow("后台常驻", "以全局键盘钩子实现，不注册为系统输入法，输入状态由托盘图标确认。"),
            new InfoRow("联网范围", "打字用的词库、配置、候选全在本地，没有云输入、不上报。联网只有三处：一是知道有没有新版本——启动 30 秒后自动查一次，之后每 12 小时查一次，只读 GitHub 上最新一版的标签，不带任何本机信息；查到新版用托盘气泡提示，点气泡打开下载页，不下载、不自动安装，同一版本只提示一次（系统关闭通知或开启勿扰时气泡可能不显示），设置「关于」页里版本号后面的「检查更新」可随时手动查一次，同一页的「打开主页」只是叫浏览器打开项目主页，本程序不发请求。二是语音输入（默认关闭）——在设置里启用并填好自己申请的豆包语音 API Key 后，说话时的音频会发给豆包（火山引擎）云端语音识别服务换回文字。三是翻译（默认关闭）——翻译引擎默认「豆包（火山方舟）」：在设置里启用并填好自己申请的火山方舟 API Key 后，要翻译的文字会发给豆包（火山引擎）方舟大模型换回译文，截图翻译还会把框选出的截图整张发给豆包视觉大模型；也可改选「本机 OCR + 云端翻译」路线：截图先在本机用随安装包带上的 PaddleOCR 模型认出文字（图片不上传），只把认出的文字、以及翻译窗口里要翻译的文字发给所选的必应网页翻译（免 Key，www.bing.com）、微软翻译（Azure Translator）或讯飞机器翻译（新）。三项都不启用就一个字节也不发。"),
        ]),
        new("模式与开关",
        [
            new InfoRow("启用/停用", "默认 Ctrl+空格，也可点托盘菜单的「启用输入法」切换。停用状态下所有按键原样交给当前程序，但这个热键本身仍旧有效。"),
            new InfoRow("切换中/英", "默认单敲左 Shift，等同于在托盘菜单的「英文输入」与中文档位之间来回，圆点同步。按住 Shift 输入大写字母、Ctrl+Shift 切换键盘布局均不触发，右 Shift 无效。"),
            new InfoRow("切换标点档", "默认 Ctrl+.，只在中文输入模式下生效；切标点档不动当前编码。"),
            new InfoRow("以上三个键", "都是设置界面里的默认值，可以各自改成别的组合键或单敲，也能不绑定。"),
            new InfoRow("托盘菜单", "自上而下：符号输入；启用输入法；启用语音输入；截图翻译；翻译…；英文标点 / 中文标点；英文输入 / 五笔输入 / 拼音输入 / 混合输入；设置…；退出。「启用输入法」打勾表示当前启用，点一下切换；「启用语音输入」打勾表示语音输入开着，点一下切换，和设置里的「启用语音输入」是同一个开关，改了立刻生效并写回配置，本机没有麦克风或还没填 API Key 时置灰不可选；「截图翻译」「翻译…」只在设置里勾了「启用翻译」后才出现，跟两个翻译快捷键等效，没填所选引擎的凭据时会提示去填；两组档位各选其一，选中项前为实心圆点。切换输入档会清除当前编码并启用输入法；未加载拼音码表时后两项不可选。使用说明和关于在设置窗口最后三页（「帮助」「说明」「关于」），托盘菜单里不再单列。"),
            new InfoRow("托盘图标", "蓝底「五」为中文模式，琥珀底「A」为英文模式，停用时为灰色「五」并标注「已停用」。"),
        ]),
        new("设置",
        [
            new InfoRow("打开", "托盘菜单「设置…」。界面里改的是那份配置的副本，点「保存」才回写文件；「取消」或直接关窗口就丢掉。"),
            new InfoRow("分页", "窗口分九页：常规、候选、词序、按程序定档、语音、翻译、帮助、说明、关于。切页不动已改的内容；底部的「保存」「取消」「恢复默认」对整份配置生效；「帮助」「说明」「关于」三页只读，不参与保存。"),
            new InfoRow("常规", "「启动档位」：输入档和标点档各选其一，只决定下次启动时的初始状态（当前档位随时能在托盘菜单里切），另有一条切换为英文时原中文编码直接上屏。「快捷键」：三个录入框，在框里按下组合键当场记下，单按 Ctrl、Alt、Shift 记成「单敲」（左右分开记，如「右 Alt 单敲」），Esc 取消，「不绑定」清空；两个功能绑到同一个键时保存会提示，不让保存。「符号面板」：出现位置可选屏幕正中或贴着光标，勾上后双击托盘图标直接打开面板。「配置文件」：显示设置文件路径，放「导出配置…」「导入配置…」两个按钮。"),
            new InfoRow("候选", "每页候选数 3–9（选词靠 1–9 数字键，所以到 9 封顶）；翻页键可选 [ ]、- =、PageUp/PageDown、← →；候选窗位置可选跟随输入光标、跟随鼠标、桌面右下角。"),
            new InfoRow("词序", "五笔、拼音各一块：填一个编码，下面列出它当前的候选，选中一项用上移、下移定次序，调好的次序就是该编码的一条规则（最多 32 条、每条 30 个词）。规则只调整同一编码内候选的先后，简码先出与拼音词频不受影响；没排进去的词照词库原本的次序排在后面。保存后当场生效。"),
            new InfoRow("语音", "「语音输入」管开关、触发键、触发方式、出字方式、语义顺滑和测试麦克风；「豆包语音识别」填 API Key 和资源 ID。API Key 单独存在本机文件里，不进配置、不随导出配置带走，「恢复默认」「导入配置」也不动它。详见下面「语音输入」一节。"),
            new InfoRow("翻译", "「翻译」管开关、两个快捷键、翻译语言、翻译引擎（必应网页翻译、微软翻译、讯飞机器翻译、豆包四选一）和本机接口开关与端口；「豆包翻译」「微软翻译（Azure）」「讯飞机器翻译（新）」填各自凭据，「必应网页翻译（免 Key）」不用填。凭据各自单独存在本机文件里，不进配置、不随导出配置带走，「恢复默认」「导入配置」也不动它们。详见下面「翻译」一节。"),
            new InfoRow("帮助", "各翻译引擎的凭据申请教程：讯飞机器翻译（新）的 APPID、APIKey、APISecret 在哪申请、免费字符包怎么领，微软翻译（Azure）、豆包（火山方舟）的 Key 怎么申请，必应网页翻译为什么不用凭据，以及常见报错怎么处理；最后一节是本机翻译接口（给 BkCAD 等本机软件调用）的接口说明和 C# 调用示例。教程里的网址可以直接点开，内容随程序自带，不联网也能看。"),
            new InfoRow("说明", "就是这一页：使用说明全文，含词条规则、快捷键、各设置项、语音输入与翻译的用法，以及标点、符号面板、候选规则、词库和使用限制。"),
            new InfoRow("关于", "版本号、作者、版权、程序目录和项目主页。版本号后面的「检查更新」当场向 GitHub 查一次最新版本（有新版本时询问是否打开下载页）；「打开主页」叫系统浏览器打开项目主页。"),
            new InfoRow("按程序定档", "一张规则表，三列：程序名、档位（英文档 / 中文档）、整窗放行。程序名只认文件名，不区分大小写，wow、Wow.exe、完整路径视为同一个，最多 32 条。表内程序获得焦点时切至该行档位，失去焦点时还原；中文档只开启中文模式，码表档沿用当前档位。勾选「整窗放行」的行不参与切档，该程序在前台时 Bob 五笔整个撒手，一个键都不拦：不组码、不弹候选框，也不响应截图翻译、语音这些快捷键，单敲 Shift 也不切档，按键原样交给程序。例如给 rustdesk.exe 勾上，用它远程控制别的电脑时，按键原样进 RustDesk 转给被控端，由那边的输入法组码、弹候选，这边不再截键，候选框也不会弹到屏幕左上角。增行用「添加一行」或「填成一条规则」（取打开设置之前位于前台的程序），删行用「删除一行」，选中一行按 Del 也一样。同一程序重复登记时保存会提示。本程序自身的窗口，以及任务栏、开始菜单、桌面等系统窗口不参与判断。远程控制软件的查看窗口（RustDesk、ToDesk、AnyDesk、向日葵、TeamViewer、VNC、Moonlight、Parsec）不用登记就自动整窗放行：键要原样交给远程会话，由被控端的输入法组码；表里给该程序单独写了规则时以表为准。远程桌面（mstsc）不在此列，它自己转发本地输入法的组码上屏。"),
            new InfoRow("配置文件", $@"{AppSettings.FilePath}。文件缺失或内容损坏时整份回默认值，不会启动失败。"),
            new InfoRow("导出配置", "「导出配置…」把界面上这一份另存成一个 json（未保存的改动也一起带走），换机器时用它。"),
            new InfoRow("导入配置", "「导入配置…」选那份 json，值先铺到界面上，点「保存」才生效，「取消」则什么也不改。文件读不进去或不是本程序的配置会提示，不会静默换成默认值。"),
            new InfoRow("恢复默认", "把界面填成默认值，还要点「保存」才落盘。"),
            new InfoRow("设置开着时", "设置窗口位于前台时，全局键盘钩子不介入任何按键；窗口关闭或切至其他程序后恢复。"),
        ]),
        new("语音输入",
        [
            new InfoRow("开启", "先在「豆包语音识别」填自己豆包语音控制台申请的 API Key，再勾上「启用语音输入」（或托盘右键「启用语音输入」打勾，两边是同一个开关；默认关闭，不启用不联网）。本机没有麦克风或还没填 API Key 时「启用语音输入」不能勾：设置里的勾选框和托盘菜单项都置灰，下面写明缺什么，填上 API Key 后马上可以勾（设置里的 Key 边填边判）。API Key 只保存在本机，不写进配置、不进安装包、不随导出配置带走。资源 ID 默认 volc.seedasr.sauc.duration（流式语音识别 2.0 小时版），开了并发版就填 volc.seedasr.sauc.concurrent。"),
            new InfoRow("触发键", "任意单键（如 F2、K）或组合键，单按 Ctrl、Alt、Shift 记成「单敲」（左右分开记，如「右 Alt 单敲」）。启用后这个键归语音用，打字时不再输入它；跟其他快捷键撞了保存会提示。"),
            new InfoRow("测试麦克风", "设置 →「语音」页「麦克风」行点「测试麦克风」：录约 3 秒，旁边的电平条跟着音量伸缩，随后显示结论——听到了声音（附峰值 dBFS，麦克风正常）、听到的声音很小、没有听到声音（检查系统里选中的麦克风、输入音量和静音开关），或打不开麦克风的原因（没有找到麦克风 / 被别的程序占着或系统不让用 / 不支持 16 kHz 格式）。不需要填 API Key、不联网。"),
            new InfoRow("触发方式", "按住说话：单敲修饰键是按住它说话、松开结束，期间按别的键照常组成 Ctrl+C 这类组合键并取消这次录音；其余触发键是按下开始、松开结束。按一下开始：每按一次在开始和结束之间切换，按住不放的连发不算再按一下。"),
            new InfoRow("出字方式", "说完后整句出字：松开后把整段录音交给一句话识别，一次拿全文再上屏。边说边出字：录音同时往实时识别接口送，定稿的句子到了就上屏；按住说话档在松手前不上屏，浮层里先显示，松手后一次送出。"),
            new InfoRow("语义顺滑", "勾上后由豆包去掉语气词、停顿词和重复词（对应接口的 enable_ddc，默认不开）。"),
            new InfoRow("取消", "录音途中按 Esc 取消；切走窗口、打开设置、停用输入法或退出程序时，正在进行的那次录音也直接作废。"),
            new InfoRow("浮层", "屏幕中线偏下浮出一条提示：录音时显示红点「正在听…」和一排随音量高低起伏的竖条，边说边出时竖条下方显示正在说的文字；松手后竖条变成一道慢波并显示「正在识别…」，完成后收起；出错时显示原因，几秒后自动收起。不抢焦点、不进任务栏。"),
            new InfoRow("隐私", "说话时的音频会发给豆包（火山引擎）云端语音识别服务换回文字，这是语音功能本身的代价；除此之外不发送任何内容。"),
        ]),
        new("翻译",
        [
            new InfoRow("开启", $"设置里勾上「启用翻译」，先选「翻译引擎」，再填所选引擎要用的凭据（选「必应网页翻译（免 Key）」不用填）；默认关闭，不启用不联网。翻译引擎默认「豆包（火山方舟）」，要在「豆包翻译」填自己火山引擎（火山方舟）控制台申请的 API Key（需开通豆包大模型 {TranslateProtocol.VisionModel} 和 {TranslateProtocol.TextModel}）；也可选「必应网页翻译（免 Key）」「微软翻译（Azure）」「讯飞机器翻译（新）」，按所选填各自凭据（必应不用填）。凭据都只保存在本机，不写进配置、不进安装包、不随导出配置带走；勾选保存时缺哪项会拦下并跳到那一格。各引擎的凭据怎么申请详见设置「帮助」页。"),
            new InfoRow("翻译引擎", "四种引擎，前三种都是「本机 OCR + 云端翻译」：截图先用随安装包带上的本机 OCR 模型（PaddleOCR PP-OCRv6 中文小模型，不联网、图片不上传）在电脑上认出文字，只把认出的文字发给所选翻译服务；首次使用先加载模型（约 1 秒内），之后每次约 0.1–0.5 秒，加载后常驻内存约 250 MB。必应网页翻译（免 Key）：把文字发给必应翻译网页（www.bing.com）自己用的翻译接口，不用任何凭据；是网页的内部接口而非公开 API，偶尔可能要求人机验证或限流。微软翻译（Azure）：需在 Azure 门户顶部搜索「翻译工具」创建单服务的 Translator 资源，部署后点「转到资源」→「密钥和终结点」复制「密钥 1」填「微软 Key」，同一页「位置/区域」的英文名（如 eastasia）填「微软区域」（免费层 F0 每月 200 万字符、不收费，但要先注册 Azure 订阅并验证支付方式（绑卡），F0 不扣费），32 种语言都支持。讯飞机器翻译（新）：需填讯飞应用的 APPID、APIKey、APISecret，只能在中外文之间互译、不支持繁体中文（申请步骤见设置「帮助」页，支持范围详见下面「翻译服务」一行）。豆包（火山方舟，默认）：截图翻译把框选的截图整张发给豆包视觉大模型一次识别并翻译，翻译窗口把文字发给豆包。翻译窗口在四种引擎下都只发文字：勾选哪个引擎就把文字发给哪个引擎对应的服务（豆包，或必应、微软、讯飞各自的服务）。"),
            new InfoRow("快捷键", "两个组合键：截图翻译默认 Ctrl+Alt+A，翻译窗口默认 Ctrl+Alt+T，都要带 Ctrl / Alt / Shift，可各自改绑。启用后这两个键归翻译用，打字时不再输入它们；跟其他快捷键撞了保存会提示。"),
            new InfoRow("截图翻译", "按下快捷键后屏幕定格，拖动鼠标框选一块带文字的区域（Esc 或右键取消），框选出的截图交给所选的翻译引擎（豆包：整张截图发给豆包视觉大模型一次识别并翻译；本机 OCR + 云端翻译：先在本机认出文字，再把文字发给所选的翻译服务），等待期间选区先原地清空成截图背景色并显示旋转等待图案，停留稍久的阶段会在下方显示一行状态（正在本机识别文字；已发送，等待翻译服务响应；已响应，正在接收译文及已收到字数），转瞬即逝的阶段不显示，译完后在同一位置一次性换成译文；整次框选只作为一个文字块，按返回的字符数和实际折行自动放大到能填满整个选区的最大整数字号（上不封顶），「设置 → 翻译 → 最小字号」是缩小的下限（默认 10pt，可设 6–72pt），缩到最小字号仍放不下才出现滚动条；译文块右上角有复制、关闭两个图标，点复制图标或按 Ctrl+C 复制译文，点关闭图标、按 Esc、右键或点选区外空白处关闭；翻译失败或没认出可翻文字时，原因直接显示在这一块里。"),
            new InfoRow("翻译服务", "本机 OCR 认出文字后发给所选的翻译服务；翻译窗口选必应网页翻译、微软翻译或讯飞机器翻译时也直接发给对应服务，不经过本机 OCR。必应网页翻译（免 Key）：不需要任何凭据，先打开 www.bing.com/translator 取一次会话（约 1 小时有效），再把文字发给必应翻译网页自己用的翻译接口，文字会发给必应；这是必应翻译网页的内部接口，不是公开 API，偶尔可能要求人机验证或限流，遇到时请过一会儿再试或换用其他引擎，32 种语言都支持。微软翻译（Azure Translator）：在 Azure 门户顶部搜索「翻译工具」创建单服务的 Translator 资源（定价层选 F0，每个订阅只能建一个），部署后点「转到资源」→「资源管理」→「密钥和终结点」复制「密钥 1」填「微软 Key」，同一页「位置/区域」的英文名（如 eastasia、southeastasia，不是终结点 URL、也不是中文区域名）填「微软区域」；免费层 F0 每月 200 万字符、不收费，但要先注册 Azure 订阅并验证支付方式（绑卡，F0 不扣费），32 种语言都支持。讯飞机器翻译（新）：用讯飞开放平台账号（www.xfyun.cn，未实名要先完成实名认证）登录控制台 →「我的应用」→ 创建新应用 → 左侧服务列表选「机器翻译」（其 WebAPI 文档即「机器翻译（新）」，接口 itrans.xf-yun.com/v1/its）→ 在应用的「服务接口认证信息」里复制 APPID、APIKey、APISecret 填上；再到机器翻译产品页（www.xfyun.cn/services/xftrans）领取新用户礼包（200 万字符，免费，有效期一年）或购买字符包，不领额度调用会报无权限或额度不足（带步骤的完整申请教程和常见报错处理见设置「帮助」页）；只能在中外文之间互译（外文译外文不行），不支持繁体中文，原文语种按文字判断、拉丁字母一律当作英文（法语、德语等译成中文也要用微软翻译）；支持简体中文和 24 种外文，葡萄牙语、意大利语、丹麦语、挪威语、芬兰语、克罗地亚语、繁体中文不支持，指定的翻译语言不在范围内时保存会拦下。"),
            new InfoRow("翻译窗口", "按下快捷键弹出「翻译」小窗：选译成什么语言；「引擎」一排并列复选框（必应、微软、讯飞、豆包）可多选，默认勾上设置里选的引擎。输入或粘贴文字后按 Ctrl+Enter 或点「翻译」，勾了几个引擎就并排显示几个结果框，每框各自显示译文、译成语言和「复制」按钮，方便对照不同引擎的差别；对某个结果不满意时再勾一个引擎，会多弹出它自己的结果框并自动用该引擎译一遍，取消勾选就收起那个框；哪个引擎出错（比如没填凭据）就在它自己的框里显示原因。窗口里照常用本机输入法打字，也能再按翻译快捷键。每个引擎把文字发给各自的服务：豆包发给豆包，必应、微软、讯飞发给各自服务。"),
            new InfoRow("本机接口", "给同一台电脑上的其他软件（如 BkCAD）直接调用翻译功能的本机 HTTP 接口：设置 →「翻译」页勾上「开放本机翻译接口」（默认已勾上）并设端口（默认 17628，可设 1024–65535），且「启用翻译」也勾着时，Bob 五笔只在 127.0.0.1 上监听，不暴露到外网、不需要管理员权限。接口有 GET /v1/ping（查状态，不要令牌）、GET /v1/engines（列默认引擎、各引擎是否可用、可选语言）、POST /v1/translate（指定或默认引擎翻译一段文字）、POST /v1/translate/compare（多引擎对照）；除 ping 外每个请求都要带请求头 X-BobIme-Token，令牌文件在 %APPDATA%\\BobIme\\translate-api-token.txt，首次开启时随机生成。接口跟着「启用翻译」总开关和「开放本机翻译接口」开关走，保存后立即监听或停止，端口被占会提示。完整接口说明、错误码和 C# 调用示例见设置「帮助」页最后一节。"),
            new InfoRow("翻译语言", "可选「自动」或指定 32 种语言之一。「自动」时中文译成英文，其他语言（英、日、韩等）一律译成简体中文。讯飞机器翻译只支持其中 25 种（简体中文和 24 种外文），其余 7 种要用必应网页翻译、微软翻译或换一种语言。"),
            new InfoRow("隐私", "截图翻译和要翻译的文字只发给所选的引擎和服务：选豆包时，框选出的截图图片会整张发给豆包（火山引擎）方舟视觉大模型，要翻译的文字也会发给豆包；选本机 OCR + 云端翻译时，截图只在本机识别、不上传，认出的文字和翻译窗口里要翻译的文字发给所选的必应网页翻译（www.bing.com）、微软翻译或讯飞机器翻译。这是翻译功能本身的代价；除此之外不发送任何内容。"),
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
}
