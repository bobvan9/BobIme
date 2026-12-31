using System.Drawing.Imaging;
using BobIme.Core;
using BobIme.Shell.Interop;
using BobIme.Shell.Speech;

namespace BobIme.Shell;

/// <summary>托盘菜单里四选一的输入档。英文档就是中文模式关掉，另三档决定挂哪本码表。</summary>
public enum InputMode
{
    English,
    Wubi,
    Pinyin,
    Mixed,
}

internal sealed class ImeApplicationContext : ApplicationContext
{
    internal const string DictArgPrefix = "--dict=";

    /// <summary>圆点跟着菜单字号走，DPI 变了不会缩成一个点。</summary>
    private static readonly int BulletSize = Math.Max(11, (SystemFonts.MenuFont?.Height ?? 20) * 3 / 5);

    private static readonly Bitmap RadioOff = Bullet(false);
    private static readonly Bitmap RadioOn = Bullet(true);

    private readonly CandidateForm _candidates;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu;
    private readonly LowLevelKeyboardHook _hook;
    private readonly FocusWatcher _focus;
    private readonly QuitWatcher _quit;
    private readonly ToolStripMenuItem[] _punctItems;
    private readonly ToolStripMenuItem[] _modeItems;
    private readonly ToolStripMenuItem _enabledItem;
    private readonly ToolStripMenuItem _voiceItem;
    private readonly StartupUpdate _startupUpdate;
    private readonly ImeController _controller;
    private readonly VoiceInputManager _voice;
    private readonly ClipboardPaster _clipboardPaster;
    private AppSettings _settings;
    private string _voiceKey = "";

    /// <summary>
    /// 进表时记下的那一档（离开时还回去）、我们顶上来的那一档、以及顶那一档的是哪个窗口。
    /// 三个都要记：用户在中途自己切过的话，当前档位已经不是我们顶的那一档，就不该还；
    /// 同一个窗口再报一次前台事件也不该把他切回来的那一次盖掉。
    /// </summary>
    private InputMode? _held;
    private InputMode? _forced;
    private nint _forcedWindow;

    /// <summary>前台窗口这一侧对按键的处置；互斥状态放一个枚举里，换前台、闸门判定都整值改写，不会留下旧标志。</summary>
    private enum ForegroundGate
    {
        /// <summary>正常组码；语义闸门开着且判定允许或问不出来时也是这一档。</summary>
        Compose,

        /// <summary>
        /// 放行名单里的程序：键一个不碰，连语音输入快捷键也不判。
        /// 远程控制窗口自动放行时仍判语音触发键，识别结果改用剪贴板粘贴上屏。
        /// </summary>
        PassThrough,

        /// <summary>前台窗口看不见（最小化、屏幕外、过小、不可激活）：键放走，不组码，快捷键照常。</summary>
        Hidden,

        /// <summary>UIA 说焦点落在按钮、列表项这类不收文本的控件上：键放走，不组码，快捷键照常。</summary>
        NonText,
    }

    /// <summary>当前前台窗口对按键的处置；钩子回调线程只读，在消息循环整值改写。</summary>
    private ForegroundGate _foregroundGate;

    /// <summary>当前整窗放行的是不是远程控制查看窗口：这类窗口仍响应语音触发键，文字走剪贴板粘贴。</summary>
    private bool _remotePassThrough;

    /// <summary>当前前台窗口归语义闸门管（看得见、不是自家或 shell 窗口、规则表里没有它）；换窗口就整值改写。</summary>
    private bool _gateArmed;

    /// <summary>前台每换一次、每次重新问 UIA 都加一；晚到的答案对不上代数就丢掉。</summary>
    private int _foregroundSerial;

    /// <summary>闸门挡着时敲键顺带补问 UIA 的最短间隔：有的程序焦点换了不发焦点事件。</summary>
    private const long ReprobeMs = 250;
    private long _lastReprobeTick;

    /// <summary>
    /// 眼下这次焦点询问是什么时刻发出去的（TickCount64）；0 表示没有悬着的询问。
    /// 一直等不到回执时非文本闸最多再压 <see cref="FocusGate.UnansweredMs"/> 就按放行处理（见 OnKeyDown）。
    /// </summary>
    private long _unansweredProbeSince;

    /// <summary>同一判定反复回来、被忽略的前台事件反复报时，排查日志最多这么久记一行；闸门真变了才每次都记。</summary>
    private const long LogThrottleMs = 3000;
    private long _lastVerdictLogTick;
    private long _lastIgnoredLogTick;

    /// <summary>进程启动时刻，卡住快照里报一下已经运行多久。</summary>
    private readonly DateTime _startedAt = DateTime.Now;

    /// <summary>连续按中英切换键疑似卡住检测（钩子那条路，单敲和组合键共用）；物理键轮询那条路见 <see cref="TapKeyPoller"/>。</summary>
    private readonly TapBurstDetector _tapBurst = new();
    private readonly TapKeyPoller _tapPoller;
    private readonly TapKeyPoller _comboPoller;
    private readonly System.Windows.Forms.Timer _tapPollTimer;
    private long _lastSilentTapLogTick;

    /// <summary>组合键形态的中英切换键当前按着的主键（0 = 没按着）和最近一次收到它的时刻，用来滤掉按住不放的自动连发。</summary>
    private uint _toggleComboVk;
    private long _toggleComboAt;

    /// <summary>排查用：最近一次被采纳的焦点判定、代数、时刻，快照里对着当前闸门看它是不是过时了。</summary>
    private string _lastFocusAnswer = "还没问过";
    private int _lastFocusAnswerSerial;
    private long _lastFocusAnswerTick;

    /// <summary>排查用：最近一次按键走了哪条处置路径和判定标志（不记键名、编码和上屏文字）。</summary>
    private string _lastKeyPath = "";
    private long _lastKeyTick;
    private bool _lastKeyConsume;
    private bool _lastKeyCommit;
    private bool _lastKeyComposing;

    private readonly FocusProbe _focusProbe = new();

    private nint _lastUserForeground;
    private SymbolForm? _symbols;
    private int _symbolHideSerial;
    private SettingsForm? _settingsForm;
    private readonly Icon _iconChinese;
    private readonly Icon _iconEnglish;
    private readonly Icon _iconDisabled;
    private readonly bool _hasPinyin;
    private string _trayText = "";

    /// <summary>队列里已经排着一条候选窗刷新；快打时中间那几码的刷新靠它合并掉。</summary>
    private bool _refreshPending;

    public ImeApplicationContext(IReadOnlyList<CodeTable> tables, AppSettings settings)
    {
        _settings = settings.Normalized();
        _controller = new ImeController(new ImeEngine(tables))
        {
            Settings = _settings,
            PageSize = _settings.PageSize,
            WubiWordOrders = _settings.WordOrders,
            PinyinWordOrders = _settings.PinyinWordOrders,
        };
        _candidates = new CandidateForm();
        _candidates.Placement = _settings.CandidatePlacement;
        _candidates.PageRequested += next =>
        {
            if (_controller.TurnPage(next))
            {
                ShowCandidates();
            }
        };

        // 提前把句柄建出来，钩子回调里的 BeginInvoke 才有投递目标。
        _ = _candidates.Handle;

        _hasPinyin = tables.Any(t => t.Source == CandidateSource.Pinyin);
        _controller.ChinesePunctuation = _settings.ChinesePunctuation;

        _menu = new ContextMenuStrip();
        _menu.Items.Add(new ToolStripMenuItem("符号输入", null, (_, _) => ShowSymbols()));
        _menu.Items.Add(new ToolStripSeparator());
        _enabledItem = new ToolStripMenuItem("启用输入法") { ImageScaling = ToolStripItemImageScaling.None };
        _enabledItem.Click += (_, _) => ToggleEnabled();
        _voiceItem = new ToolStripMenuItem("启用语音输入") { ImageScaling = ToolStripItemImageScaling.None };
        _voiceItem.Click += (_, _) => ToggleVoice();
        _menu.Items.Add(_enabledItem);
        _menu.Items.Add(_voiceItem);
        _menu.Items.Add(new ToolStripSeparator());
        _punctItems = [PunctItem("英文标点", false), PunctItem("中文标点", true)];
        _modeItems = [ModeItem("英文输入", InputMode.English), ModeItem("五笔输入", InputMode.Wubi),
            ModeItem("拼音输入", InputMode.Pinyin), ModeItem("混合输入", InputMode.Mixed)];
        _menu.Items.AddRange([.. _punctItems, new ToolStripSeparator(), .. _modeItems]);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("设置…", null, (_, _) => ShowSettings()));
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("退出", null, (_, _) => ExitThread()));
        // 麦克风可能运行中才插上、Key 文件也可能被外面改掉，打开菜单时重判一次能不能启用语音输入。
        _menu.Opening += (_, _) => RefreshVoiceGate();

        _iconChinese = LoadIcon("app.ico") ?? SystemIcons.Application;
        _iconEnglish = LoadIcon("app-en.ico") ?? _iconChinese;
        _iconDisabled = Grayscale(_iconChinese);

        _tray = new NotifyIcon
        {
            Icon = _iconChinese,
            Text = "Bob 五笔",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _tray.MouseDoubleClick += (_, _) =>
        {
            if (_settings.TrayDoubleClickOpensSymbols)
            {
                ShowSymbols();
            }
        };

        // 安装程序和注销关机都会请我们退出，得有人答这一声；不走托盘菜单那条路，退不干净。
        _quit = new QuitWatcher(() => Post(ExitThread));

        // 启动更新：起来一会儿就请计划任务立刻跑一次（查不到任务就自己跑 --auto-update），不再弹气泡。
        _startupUpdate = new StartupUpdate();

        // 语音输入：API Key 单独存一个文件，不跟配置一起导出；没麦克风或没填 Key 时不能启用（见 RefreshVoiceGate）。
        _voiceKey = VoiceCredential.Load();
        _clipboardPaster = new ClipboardPaster();
        _voice = new VoiceInputManager(Post, CommitVoiceText);
        _voice.Configure(_settings, _voiceKey);

        // 启动档要在菜单和托盘都建好之后再挑，SyncStatus 才有东西可以点亮。
        ApplyStartupMode(_settings.StartupMode);

        _hook = new LowLevelKeyboardHook
        {
            OnKeyDown = OnKeyDown,
            OnKeyUp = OnKeyUp,
            OnTap = OnTapKey,
            OnMouseDown = OnGlobalMouseDown,
        };
        _hook.TapKey = TapKeyOf(_settings.EnglishToggle);
        _hook.DeferAlt = ShouldDeferAlt;
        _hook.DeferAltWithShift = ShouldDeferAltWithShift;
        _hook.Install();

        // 钩子活性兜底：钩子被系统静默摘掉或不再回调时，钩子里的单敲判定永远不会响，
        // 由这个定时器读物理键态补上连续按切换键检测（见 PollTapKey）。
        _tapPoller = new TapKeyPoller(() => _hook.LastTapKeyTick, () => _hook.LastTapKeyWasUp);
        _comboPoller = TapKeyPoller.ForCombo(() => _hook.LastEventTick);
        _tapPollTimer = new System.Windows.Forms.Timer { Interval = TapKeyPoller.IntervalMs };
        _tapPollTimer.Tick += (_, _) => PollTapKey();
        _tapPollTimer.Start();

        // 窗口事件钩子只管前台换人和窗口里换焦点控件：开机时已经在前台的那个窗口自己补一次，不等事件。
        _focusProbe.Trace = InputLog.Write;
        _focus = new FocusWatcher { OnForeground = OnForegroundChanged, OnFocus = OnFocusChanged };
        _focus.Install();
        _lastUserForeground = Native.GetForegroundWindow();
        OnForegroundChanged(_lastUserForeground);
        SyncStatus();
    }

    /// <summary>单敲形态才有监听键，组合键形态在 <see cref="ImeController"/> 里判。</summary>
    private static uint TapKeyOf(KeyBinding binding) => binding.IsTap ? binding.Vk : 0;

    /// <summary>
    /// 启动档只决定开机那一下：没挂拼音码表时拼音档和混输档都退回纯五笔，
    /// 免得圆点落在一个灰掉的菜单项上。
    /// </summary>
    private void ApplyStartupMode(InputMode mode)
    {
        SetMode(!_hasPinyin && mode is InputMode.Pinyin or InputMode.Mixed ? InputMode.Wubi : mode);
    }

    private ToolStripMenuItem PunctItem(string label, bool chinese)
    {
        var item = new ToolStripMenuItem(label)
        {
            Tag = chinese,
            ImageScaling = ToolStripItemImageScaling.None,
        };
        item.Click += (_, _) =>
        {
            _controller.ChinesePunctuation = chinese;
            SyncStatus();
        };
        return item;
    }

    private ToolStripMenuItem ModeItem(string label, InputMode mode)
    {
        var item = new ToolStripMenuItem(label)
        {
            Tag = mode,
            ImageScaling = ToolStripItemImageScaling.None,
            Enabled = mode is InputMode.English or InputMode.Wubi || _hasPinyin,
        };
        item.Click += (_, _) => SetMode(mode);
        return item;
    }

    /// <summary>
    /// 换前台窗口时按「按程序定档」规则表处置。这条跑在窗口事件的回调里，只读进程名，别在这里问 UIA
    /// （语义闸门那一次 UIA 查询丢给 <see cref="FocusProbe"/> 的后台线程，答案回来再改闸）。
    /// 自家的窗口（设置界面、消息框）不参与：它们是弹出来给人打字的，
    /// 跟着规则表走会把用户正在填的内容搅掉。任务栏、桌面这类 shell 窗口同样不参与：
    /// 点托盘就会让它们成为前台，当成「离开表」的话，菜单还没打开档位就先还回去了。
    /// </summary>
    private void OnForegroundChanged(nint hwnd)
    {
        // 候选窗、符号面板这类自家浮层带 WS_EX_NOACTIVATE，不是用户切换的目标窗口。
        // 系统偶尔会把刚显示出来的浮层报成前台，这时当没看见：当成「切到自家窗口」会松开语义闸门，
        // 浮层收起后若不再来前台事件，闸就一直回不来了。
        if (WindowInfo.IsOwnProcess(hwnd) && WindowInfo.HasNoActivate(hwnd))
        {
            LogIgnoredForeground(() => $"自家不抢焦点的浮层 {WindowInfo.Describe(hwnd)}");
            return;
        }

        // 后台窗口（不是当前前台的那个）内部改焦点、刷新、弹不带激活的浮层时，系统也会夹带一条
        // EVENT_SYSTEM_FOREGROUND，事件里报的是那个后台窗口，GetForegroundWindow() 却仍是原前台。
        // 只认此刻真正的前台：否则后台窗口若是「看不见」的就误关整窗闸门、且再没有真前台事件来松开，
        // 原来的前台窗口就一直打不了字，非得再点一次才行。
        if (hwnd != Native.GetForegroundWindow())
        {
            LogIgnoredForeground(() => $"后台窗口的假前台事件 {WindowInfo.Describe(hwnd)}（此刻真前台 {WindowInfo.Describe(Native.GetForegroundWindow())}）");
            return;
        }

        // 录音途中切走窗口（包括弹出自家设置、点任务栏）：说的字不知道该落哪，直接取消。
        // 真有会话时才去读事件窗口的详情，平时换前台不读窗口信息、不写日志。
        var foregroundDetail = _voice.HasSession ? WindowInfo.Describe(hwnd) : null;
        _voice.Cancel("前台窗口变了", foregroundDetail);
        ApplyForeground(hwnd);
    }

    /// <summary>
    /// 换前台的正文：按 <paramref name="hwnd"/> 重判闸门、规则表和档位。除了前台事件，
    /// 隐藏前台恢复可见后的重判也走这里（见 <see cref="TryRecoverHiddenGate"/>）。
    /// </summary>
    private void ApplyForeground(nint hwnd)
    {
        var serial = ++_foregroundSerial;
        _unansweredProbeSince = 0;
        if (hwnd == 0 || WindowInfo.IsOwnProcess(hwnd) || WindowInfo.IsShellWindow(hwnd))
        {
            // 档位的事不参与，但整窗放行和语义闸门都要松开：在游戏里打开设置界面，
            // 那格的程序名还得照常打字。
            _foregroundGate = ForegroundGate.Compose;
            _remotePassThrough = false;
            _gateArmed = false;
            InputLog.Write($"前台换成 {WindowInfo.Describe(hwnd)}：自家或 shell 窗口不参与，闸={GateName(_foregroundGate)}");
            return;
        }

        var exeName = WindowInfo.ExeName(hwnd);
        var rule = WindowRule.Find(_settings.WindowRules, exeName);

        // 远程控制软件的查看窗口自动整窗放行：键原样交给远程会话，由被控端的输入法组码。
        // 不挡的话，RustDesk 的 Flutter 查看窗在 UIA 里只报一个 Pane、语义闸门会放行，
        // 控制端就在这儿组码吞键，字母根本到不了远程页面（2026-12-20）。定档规则表里单独写过
        // 这个程序的规则时以规则表为准：那是用户点名要在这儿打字的窗口。
        // 这一条要排在「看不见」判定**之前**：BkRemote/RustDesk 的会话窗自报「最小化 / 不可见」
        // （看得见的是它容器里的子窗，顶层拿到的那个停在 -32000），照普通窗口判就成了隐藏前台——
        // 用户在远程窗口里打字、按语音全都落空（2026-12-31 语音识别完、文字进不了远端就是这个）。
        if (rule is null && RemoteViewer.IsViewer(exeName))
        {
            _lastUserForeground = hwnd;
            _candidates.RequestRelocate();
            EnterBlocked(ForegroundGate.PassThrough, remotePassThrough: true);
            _gateArmed = false;
            InputLog.Write($"前台换成 {WindowInfo.Describe(hwnd)}：远程控制窗口自动放行，闸={GateName(_foregroundGate)}");
            return;
        }

        // 系统会把停在屏幕外或藏起来的窗口（WPF 辅助窗、最小化的程序）点成前台：
        // 键发进去没人接，光标也找不到。这时组码只会白白吞键，候选窗还会按鼠标位弹到屏幕角上。
        if (WindowInfo.IsUnseen(hwnd, out var unseenWhy))
        {
            EnterBlocked(ForegroundGate.Hidden);
            _gateArmed = false;
            InputLog.Write($"前台换成 {WindowInfo.Describe(hwnd)}：看不见（{unseenWhy}），闸={GateName(_foregroundGate)}");
            return;
        }

        _lastUserForeground = hwnd;
        _candidates.RequestRelocate();

        // 放行名单里的窗口：键一个不碰，档位也不替他顶，手上那半截编码先丢掉，
        // 免得切出去之后某个键把它顶上屏。
        if (WindowPassThrough.Matches(_settings.PassThroughWindows, exeName))
        {
            EnterBlocked(ForegroundGate.PassThrough, remotePassThrough: RemoteViewer.IsViewer(exeName));
            _gateArmed = false;
            InputLog.Write($"前台换成 {WindowInfo.Describe(hwnd)}：放行名单整窗放行，闸={GateName(_foregroundGate)}");
            return;
        }

        _foregroundGate = ForegroundGate.Compose;
        _remotePassThrough = false;
        // 语义闸门默认放行，只问规则表不管的窗口：表里勾了档位的程序就是用户点名的输入对象，
        // 不再用 UIA 猜它收不收文本。答案在后台回来，对不上这轮代数就丢掉。
        _gateArmed = rule is null;
        InputLog.Write(
            $"前台换成 {WindowInfo.Describe(hwnd)}：{(rule is null ? "语义闸门装" : $"规则表 {rule.Mode} 只定档不装语义闸门")}，闸={GateName(_foregroundGate)}");
        if (_gateArmed)
        {
            StartFocusProbe(serial);
        }

        var target = ModeOnTarget(rule);
        if (target is not null)
        {
            if (ModeOnFocus.ShouldApply(CurrentMode, target, hwnd == _forcedWindow))
            {
                // 记下的是用户自己那一档：表里两个程序来回切时别把上一个窗口顶的档当成他的选择。
                _held ??= CurrentMode;
                _forced = target.Value;
                _forcedWindow = hwnd;
                SetMode(target.Value);
            }

            return;
        }

        var restore = ModeOnFocus.ModeToRestore(_held, _forced, CurrentMode);
        _held = null;
        _forced = null;
        _forcedWindow = 0;
        if (restore is not null)
        {
            SetMode(restore.Value);
        }
    }

    /// <summary>
    /// 同一个前台窗口里焦点换了控件不发前台事件（从按钮 Tab 到输入框、浏览器里点完侧栏点正文）：
    /// 再听焦点事件，借它把语义闸门重新问一次。只认当前前台窗口自己的焦点事件。
    /// </summary>
    private void OnFocusChanged(nint hwnd)
    {
        if (hwnd == 0 || !_gateArmed)
        {
            return;
        }

        var foreground = Native.GetForegroundWindow();
        if (foreground == 0 || WindowInfo.IsOwnProcess(foreground)
            || Native.GetAncestor(hwnd, Native.GA_ROOT) != foreground)
        {
            return;
        }

        StartFocusProbe(++_foregroundSerial);
    }

    /// <summary>
    /// 进入不组码的状态（看不见、整窗放行、非文本焦点）：手上那半截编码丢掉、候选窗收起。
    /// 同一状态重复报（同一窗口重复事件、闸门重复判 Block）就不必再收一次。
    /// </summary>
    private void EnterBlocked(ForegroundGate gate, bool remotePassThrough = false)
    {
        _remotePassThrough = remotePassThrough;
        if (_foregroundGate != gate)
        {
            _controller.Reset();
            _candidates.HideComposition();
        }

        _foregroundGate = gate;
    }

    /// <summary>
    /// 隐藏前台是换前台那一瞬间拍的照：从最小化/任务栏恢复、桌面切换动画里，前台事件到的时候窗口可能
    /// 还没摆出来，被 <see cref="WindowInfo.IsUnseen(nint)"/> 判成看不见（2026-12-19 晚 Qoder 从任务栏
    /// 点回来时就这样）；之后用户一直待在这个窗口里，就再也没有前台事件来重判，字母全放走、
    /// Shift 单敲被拦，看着就是「只能打英文」。敲键、单敲时拿此刻真正的前台再看一眼，已经看得见
    /// 就按它重走一遍换前台，这一键照常处理，不必切一下窗口才恢复。重判后仍不放行（整窗放行）返回 false。
    /// </summary>
    private bool TryRecoverHiddenGate()
    {
        var foreground = Native.GetForegroundWindow();
        if (WindowInfo.IsUnseen(foreground))
        {
            return false;
        }

        InputLog.Write($"隐藏前台重判：{WindowInfo.Describe(foreground)} 已经看得见");
        ApplyForeground(foreground);
        return _foregroundGate is not (ForegroundGate.Hidden or ForegroundGate.PassThrough);
    }

    /// <summary>被当没看见的前台事件（自家浮层、后台窗口的假前台）按节流记排查日志，免得刷屏。</summary>
    private void LogIgnoredForeground(Func<string> what)
    {
        var now = Environment.TickCount64;
        if (now - _lastIgnoredLogTick < LogThrottleMs)
        {
            return;
        }

        _lastIgnoredLogTick = now;
        InputLog.Write($"忽略前台事件：{what()}");
    }

    private static string GateName(ForegroundGate gate) => gate switch
    {
        ForegroundGate.Compose => "组码",
        ForegroundGate.PassThrough => "整窗放行",
        ForegroundGate.Hidden => "隐藏前台",
        _ => "非文本焦点",
    };

    private static string DescribeAnswer(FocusAnswer answer)
    {
        var verdict = answer.Verdict switch
        {
            FocusVerdict.Allow => "放行",
            FocusVerdict.Block => "拦截",
            _ => "问不出来",
        };
        var basis = answer.HasTextPattern ? "带 TextPattern"
            : answer.ControlType is { } type ? $"控件类型 {type}"
            : "焦点元素或控件类型取不到";
        return $"{verdict}（{basis}，{answer.ElapsedMs} ms）";
    }

    /// <summary>
    /// 把一次「问当前焦点能不能收文本」丢给后台线程；答案回到 UI 线程再核对代数，过期的直接丢。
    /// 记下这次询问是什么时刻发出去的：一直等不到回执时给非文本闸兜底（见 OnKeyDown）。
    /// </summary>
    private void StartFocusProbe(int serial)
    {
        if (_unansweredProbeSince == 0)
        {
            _unansweredProbeSince = Environment.TickCount64;
        }

        _focusProbe.Request(answer => Post(() => ApplyFocusVerdict(serial, answer)));
    }

    private void ApplyFocusVerdict(int serial, FocusAnswer answer)
    {
        if (serial != _foregroundSerial || !_gateArmed)
        {
            return;
        }

        // 回执到了（不管说什么）就算这次询问有了下文，超时计时归零。
        _unansweredProbeSince = 0;
        _lastFocusAnswer = DescribeAnswer(answer);
        _lastFocusAnswerSerial = serial;
        _lastFocusAnswerTick = Environment.TickCount64;
        var before = _foregroundGate;
        if (answer.Verdict == FocusVerdict.Block)
        {
            // 只有说得很死的非文本焦点才关闸。
            EnterBlocked(ForegroundGate.NonText);
        }
        else
        {
            // Allow 放行；问不出来（目标忙、没实现无障碍、焦点切换的那一下 UIA 还没转过弯）也按放行处理，
            // 已经关着的闸同样松开——不能因为目标程序 UIA 一直答不上来把用户永远锁在非文本态里。
            _foregroundGate = ForegroundGate.Compose;
        }

        var now = Environment.TickCount64;
        if (_foregroundGate == before && now - _lastVerdictLogTick < LogThrottleMs)
        {
            return;
        }

        _lastVerdictLogTick = now;
        InputLog.Write($"焦点判定 {DescribeAnswer(answer)}（代数 {serial}）→ 闸={GateName(_foregroundGate)}");
    }

    /// <summary>
    /// 敲键时顺带补问一次 UIA，限频：焦点事件没等到或 UIA 当时还没转过弯时，
    /// 下一次按键之前把闸扳到位。
    /// </summary>
    private void ReprobeFocusOnKey()
    {
        var now = Environment.TickCount64;
        if (now - _lastReprobeTick < ReprobeMs)
        {
            return;
        }

        _lastReprobeTick = now;
        StartFocusProbe(++_foregroundSerial);
    }

    /// <summary>
    /// 这条规则要顶哪一档：表里没有就返回 <c>null</c> 不插手，
    /// 英文档直接切英文，中文档要「中文模式开着、码表档原样」。
    /// 一个程序在表里只有一条（<see cref="WindowRule.Normalize"/> 按文件名去重），所以不会两头对着干。
    /// </summary>
    private InputMode? ModeOnTarget(WindowRule? rule) => rule switch
    {
        null => null,
        { Mode: WindowMode.English } => InputMode.English,
        _ => ChineseMode,
    };

    /// <summary>中文模式开着时会是哪一档——只看控制器挂着的码表，英文档期间它没被动过。</summary>
    private InputMode ChineseMode => _controller.ActiveSource switch
    {
        CandidateSource.Wubi => InputMode.Wubi,
        CandidateSource.Pinyin => InputMode.Pinyin,
        _ => InputMode.Mixed,
    };

    private void SetMode(InputMode mode)
    {
        if (mode == InputMode.English)
        {
            _controller.SetChineseMode(false);
        }
        else
        {
            _controller.ActiveSource = mode switch
            {
                InputMode.Wubi => CandidateSource.Wubi,
                InputMode.Pinyin => CandidateSource.Pinyin,
                _ => null,
            };
            _controller.SetChineseMode(true);
        }

        // 挑档就是打算用，总开关顺手开回来，不然点完打字没反应像是坏了。
        _controller.Enabled = true;
        _candidates.HideComposition();
        SyncStatus();
    }

    /// <summary>托盘菜单「启用输入法」和 Ctrl+Space 热键改的是同一个开关，收尾一律走 SyncStatus。</summary>
    private void ToggleEnabled()
    {
        _controller.Enabled = !_controller.Enabled;
        SyncStatus();
    }

    /// <summary>托盘菜单「启用语音输入」和设置里的「启用语音输入」是同一个开关；从托盘改完立刻生效并写回配置。</summary>
    private void ToggleVoice()
    {
        _settings.VoiceEnabled = !_settings.VoiceEnabled;
        SaveSettings();
        _voice.Configure(_settings, _voiceKey);
        SyncStatus();
    }

    /// <summary>把当前设置写回 settings.json；写不进去只弹框说明，本次运行照常生效。</summary>
    private void SaveSettings()
    {
        try
        {
            _settings.Save();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"设置没能写入 {AppSettings.FilePath}：{ex.Message}\n本次改动只在当前这次运行里有效。",
                "Bob 五笔");
        }
    }

    /// <summary>
    /// 没有麦克风或没填 API Key 时语音输入不能启用：菜单项置灰，已经打开的开关当场收回并写回配置。
    /// 每次刷状态和打开托盘菜单时都重看一遍，插上麦克风或填好 Key 之后就恢复可选。
    /// </summary>
    private void RefreshVoiceGate()
    {
        var blocked = !VoiceAvailability.CanEnable(MicrophoneCapture.HasDevice, _voiceKey);
        _voiceItem.Enabled = !blocked;
        if (blocked && _settings.VoiceEnabled)
        {
            _settings.VoiceEnabled = false;
            SaveSettings();
            _voice.Configure(_settings, _voiceKey);
        }

        _voiceItem.Checked = _settings.VoiceEnabled;
    }

    private InputMode CurrentMode => !_controller.ChineseMode ? InputMode.English : ChineseMode;

    private static Bitmap Bullet(bool on)
    {
        var bmp = new Bitmap(BulletSize, BulletSize);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var ring = new Rectangle(0, 0, BulletSize - 1, BulletSize - 1);
        using (var pen = new Pen(SystemColors.ControlDark))
        {
            g.DrawEllipse(pen, ring);
        }

        if (on)
        {
            var pad = Math.Max(2, BulletSize / 4);
            using var brush = new SolidBrush(SystemColors.ControlText);
            g.FillEllipse(
                brush, ring.X + pad, ring.Y + pad, ring.Width - pad * 2 + 1, ring.Height - pad * 2 + 1);
        }

        return bmp;
    }

    // 托盘按系统的 SM_CXSMICON 挑 .ico 里最贴近的一档，别拿 256 的大图去缩放。
    private static Icon? LoadIcon(string file)
    {
        var path = Path.Combine(AppContext.BaseDirectory, file);
        return File.Exists(path) ? new Icon(path, SystemInformation.SmallIconSize) : null;
    }

    // 停用时的图标：把中文档那张去色，16 像素的托盘上也一眼看得出灰了，不用再往仓库里塞一份图标文件。
    private static Icon Grayscale(Icon source)
    {
        using var colored = source.ToBitmap();
        using var gray = new Bitmap(colored.Width, colored.Height);
        using (var g = Graphics.FromImage(gray))
        using (var attributes = new ImageAttributes())
        {
            attributes.SetColorMatrix(new ColorMatrix(
            [
                [0.299f, 0.299f, 0.299f, 0f, 0f],
                [0.587f, 0.587f, 0.587f, 0f, 0f],
                [0.114f, 0.114f, 0.114f, 0f, 0f],
                [0f, 0f, 0f, 1f, 0f],
                [0f, 0f, 0f, 0f, 1f],
            ]));
            g.DrawImage(colored, new Rectangle(0, 0, colored.Width, colored.Height), 0, 0,
                colored.Width, colored.Height, GraphicsUnit.Pixel, attributes);
        }

        // GetHicon 给的句柄归我们所有，从它克隆出托管的 Icon 之后要还给系统。
        var handle = gray.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            Native.DestroyIcon(handle);
        }
    }

    private void OnTapKey()
    {
        // 整窗放行、看不见的前台、非文本焦点都不归输入法切档；
        // 看不见的前台先看窗口是不是已经恢复可见（见 TryRecoverHiddenGate），恢复了就照常切档。
        if (_foregroundGate == ForegroundGate.Hidden)
        {
            TryRecoverHiddenGate();
        }

        // 一直按切档键多半是切了没反应：钩子这里每一下都记着，凑满一轮就把现场快照交给消息循环去写，
        // 别在钩子回调里开文件。
        NoteToggleBurst(Environment.TickCount64);

        if (_foregroundGate != ForegroundGate.Compose)
        {
            InputLog.Write($"单敲切档被拦：闸={GateName(_foregroundGate)}");
            return;
        }

        var decision = _controller.ToggleChineseMode();
        InputLog.Write(_controller.Enabled
            ? $"单敲切档 → {(_controller.ChineseMode ? "中文" : "英文")}"
            : "单敲切档：输入法停用中，不切");
        Post(() => Apply(decision));
    }

    // 钩子回调里只判断，上屏和刷窗都挪回消息循环，退出途中丢一次没关系。
    // 句柄没了有两种说法：Dispose 过的报 ObjectDisposedException，只是拆掉的报 InvalidOperationException。
    // 哪一个都不能让它冲出钩子回调——那是一次说不清原因的崩溃，卸载还在半路上。
    private void Post(Action work)
    {
        try
        {
            _candidates.BeginInvoke(work);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// 钩子线程调用：当前生效的快捷键里有没有不带 Ctrl 的 Alt 组合键。
    /// 有就先把物理 Alt 扣住，等下一个键判完是不是我们的组合键，免得目标程序只收到 Alt 就弹菜单。
    /// </summary>
    private bool ShouldDeferAlt()
    {
        if (_foregroundGate == ForegroundGate.PassThrough)
        {
            return _remotePassThrough && _controller.Enabled && _voice.UsesPlainAltTrigger;
        }

        if (_controller.Enabled && _voice.UsesPlainAltTrigger)
        {
            return true;
        }

        return _controller.HasActivePlainAltCombo;
    }

    /// <summary>
    /// 当前生效的快捷键里有没有带 Shift 的 Alt 组合键。没有的话，Alt 扣着时一看到 Shift
    /// 就先把 Alt 补下去，Alt+Shift 切输入语言照常生效；有的话得继续等主键，不能漏 Alt 给目标程序。
    /// </summary>
    private bool ShouldDeferAltWithShift()
    {
        if (_foregroundGate == ForegroundGate.PassThrough)
        {
            return _remotePassThrough && _controller.Enabled && _voice.UsesShiftedPlainAltTrigger;
        }

        if (_controller.Enabled && _voice.UsesShiftedPlainAltTrigger)
        {
            return true;
        }

        return _controller.HasActiveShiftedPlainAltCombo;
    }

    private bool OnKeyDown(KeyEvent key)
    {
        // 中英切换键被反复按下多半是卡住了：组合键形态在这里记，不管闸门放不放行；
        // 单敲形态由钩子在抬起时回调 OnTapKey 记（见 NoteToggleBurst）。
        if (_settings.EnglishToggle.IsCombo)
        {
            NoteToggleCombo(key);
        }

        // 整窗放行时回到这儿：不判快捷键、不吃键，Ctrl+Space 那一条本来要吞键，所以闸门得排在它前面。
        // 远程控制查看窗例外：仍判语音触发键，识别结果走剪贴板粘贴，其余键照旧原样交给远程会话。
        if (_foregroundGate == ForegroundGate.PassThrough)
        {
            if (_remotePassThrough && _controller.Enabled && _voice.OnKeyDown(key))
            {
                NoteKey("远程控制窗口语音触发键，归语音", consume: true, composing: _controller.IsComposing);
                return true;
            }

            NoteKey("整窗放行", consume: false, composing: _controller.IsComposing);
            return false;
        }

        // 语音触发键排在最前面：语音启用时这个键归语音用，不再落到输入法那边。
        if (_controller.Enabled && _voice.OnKeyDown(key))
        {
            NoteKey("语音触发键，归语音", consume: true, composing: _controller.IsComposing);
            return true;
        }

        // 前台窗口看不见（见 OnForegroundChanged）：组了码也没处上屏，键放走。
        // 那个判定是换前台那一瞬间的：恢复中的窗口当时可能还没显出来，敲键时再看一眼，看得见就重判（见 TryRecoverHiddenGate）。
        if (_foregroundGate == ForegroundGate.Hidden && !TryRecoverHiddenGate())
        {
            NoteKey("隐藏前台，放行", consume: false, composing: _controller.IsComposing);
            return false;
        }

        // 焦点明确落在按钮、列表项这类不收文本的控件上：键照常落进程序，不组码不出候选。
        var gateNote = "";
        if (_foregroundGate == ForegroundGate.NonText)
        {
            // 焦点询问一直没回执（卡在目标进程的 UIA 调用上、或答案在半路丢了）时不能把人锁在这儿：
            // 等够 FocusGate.UnansweredMs 就按放行处理，这一键照常组码，不必点托盘再点回来。
            if (FocusGate.PendingExpired(Environment.TickCount64, _unansweredProbeSince))
            {
                InputLog.Write($"焦点询问 {FocusGate.UnansweredMs} ms 没回执，闸=非文本焦点 → 组码（按放行处理）");
                _foregroundGate = ForegroundGate.Compose;
                _unansweredProbeSince = 0;
                gateNote = "非文本询问超时放行→";
            }
            else
            {
                ReprobeFocusOnKey();
                NoteKey("非文本焦点，放行", consume: false, composing: _controller.IsComposing);
                return false;
            }
        }

        // 闸门开着时敲键也顺带补问一次（限频）：有的程序焦点换了不发焦点事件，
        // 有的在焦点刚换的那一下 UIA 还没转过弯，别让闸门停在过时的判定上。
        if (_gateArmed)
        {
            ReprobeFocusOnKey();
        }

        var decision = _controller.OnKeyDown(key);
        var committed = decision.CommitText is { Length: > 0 };
        NoteKey(
            gateNote + (committed ? "控制器上屏" : decision.Consume ? "控制器吞键" : "控制器放行"),
            decision.Consume, decision.Composing, committed);
        Post(() => Apply(decision));
        return decision.Consume;
    }

    /// <summary>排查用：记下最近一次按键的处置，只记路径和标志，不记键名和内容。</summary>
    private void NoteKey(string path, bool consume, bool composing, bool commit = false)
    {
        _lastKeyTick = Environment.TickCount64;
        _lastKeyPath = path;
        _lastKeyConsume = consume;
        _lastKeyCommit = commit;
        _lastKeyComposing = composing;
    }

    /// <summary>
    /// 钩子活性兜底：每隔 <see cref="TapKeyPoller.IntervalMs"/> 读一次中英切换键的物理键态——
    /// 单敲形态看切档键本身，组合键形态看主键和要求的修饰键是否一起按着——看到它按下又抬起、
    /// 钩子却没收到这次事件（或只收到按下没收到抬起），就怀疑低级键盘钩子哑了。
    /// 单次按节流记一行，连续几次凑满一轮就采一份现场快照。
    /// </summary>
    private void PollTapKey()
    {
        var binding = _settings.EnglishToggle;
        if (binding.IsNone)
        {
            _tapPoller.Reset();
            _comboPoller.Reset();
            return;
        }

        var now = Environment.TickCount64;
        SilentTap? observed;
        if (binding.IsTap)
        {
            _comboPoller.Reset();
            observed = _tapPoller.Observe(now, binding.Vk, InputDiagnostics.IsPhysicallyDown(binding.Vk));
        }
        else
        {
            _tapPoller.Reset();
            var down = InputDiagnostics.IsPhysicallyDown(binding.Vk)
                && InputDiagnostics.ModifiersMatchPhysical(binding);
            observed = _comboPoller.Observe(now, binding.Vk, down);
        }

        if (observed is not { } tap)
        {
            return;
        }

        // 锁屏、登录、UAC 的安全桌面本来就不给普通桌面的钩子送按键，别当成钩子哑了。
        // 只在真的看到「钩子没接住」时才查前台进程名，平时 50 ms 一跳不碰跨进程调用。
        if (IsSecureDesktop(WindowInfo.ExeName(Native.GetForegroundWindow())))
        {
            _tapPoller.Reset();
            _comboPoller.Reset();
            return;
        }

        var hookState = DescribeHookState(tap, binding.IsTap);
        var toggleName = binding.Display;
        if (tap.Burst is { } burst)
        {
            CollectStuckSnapshot(
                $"按键轮询：中英切换键（{toggleName}）连续 {burst.Taps} 次按下又抬起、钩子却没接住"
                + $"（间隔 {string.Join("/", burst.GapsMs)} ms，最后一下按住 {tap.HeldMs} ms，{hookState}）");
            return;
        }

        if (now - _lastSilentTapLogTick < LogThrottleMs)
        {
            return;
        }

        _lastSilentTapLogTick = now;
        InputLog.Write($"按键轮询：中英切换键（{toggleName}）按下 {tap.HeldMs} ms 后抬起，钩子没接住（{hookState}）");
    }

    /// <summary>单敲形态对照钩子有没有收到这个键的按下/抬起；组合键形态只对照钩子最近有没有收到过按键。</summary>
    private static string DescribeHookState(SilentTap tap, bool isTapBinding)
    {
        if (!isTapBinding)
        {
            return tap.HookSawTapKeyAgeMs is not { } eventAge
                ? "钩子一直没收到过按键"
                : $"钩子最后一次收到按键是 {eventAge} ms 前";
        }

        return tap.HookSawTapKeyAgeMs is not { } age
            ? "钩子还没收到过这个键"
            : $"钩子最后一次收到这个键是 {age} ms 前（{(tap.HookLastWasUp ? "抬起" : "按下")}）";
    }

    private static bool IsSecureDesktop(string? exeName) => exeName is not null
        && (exeName.Equals("LockApp.exe", StringComparison.OrdinalIgnoreCase)
            || exeName.Equals("LogonUI.exe", StringComparison.OrdinalIgnoreCase)
            || exeName.Equals("consent.exe", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 中英切换键被连续按下（或轮询发现钩子没接住）疑似卡住时采集现场：控制器、键位、闸门、上次焦点判定、
    /// 档位记账、此刻前台与规则、最近一次按键、候选窗、钩子内部状态、物理修饰键对照，连同内存里
    /// 最近几十条输入日志一起写进 input-YYYY-MM-DD.log。只记状态和计数，不记编码内容、上屏文字和语音 Key。
    /// </summary>
    private void CollectStuckSnapshot(string trigger)
    {
        var now = DateTime.Now;
        var tick = Environment.TickCount64;
        var foreground = Native.GetForegroundWindow();
        var unseen = WindowInfo.IsUnseen(foreground, out var unseenWhy);
        var exeName = WindowInfo.ExeName(foreground);
        var rule = WindowRule.Find(_settings.WindowRules, exeName);
        var passThrough = WindowPassThrough.Matches(_settings.PassThroughWindows, exeName);
        var details = new List<string>
        {
            $"快照：{UpdateChecker.CurrentBuild()}，系统 {Environment.OSVersion.VersionString}，进程 {Environment.ProcessId}，"
                + $"已运行 {(now - _startedAt).TotalMinutes:F1} min",
            $"控制器：启用={InputDiagnostics.YesNo(_controller.Enabled)}，中文模式={InputDiagnostics.YesNo(_controller.ChineseMode)}，"
                + $"码表={DescribeSource(_controller.ActiveSource)}，组码中={InputDiagnostics.YesNo(_controller.IsComposing)}，"
                + $"编码长度={_controller.Buffer.Length}，候选数={_controller.Candidates.Count}，页={_controller.Page}/{_controller.Pages}",
            $"键位：中英={BindingText(_settings.EnglishToggle)}，标点={BindingText(_settings.PunctuationToggle)}，"
                + $"启用={BindingText(_settings.EnabledToggle)}，语音={BindingText(_settings.VoiceTrigger)}；"
                + $"单敲切英文提交编码={InputDiagnostics.YesNo(_settings.EnglishToggleCommitsCode)}，"
                + $"语音启用={InputDiagnostics.YesNo(_settings.VoiceEnabled)}，语音会话中={InputDiagnostics.YesNo(_voice.HasSession)}；"
                + $"规则 {_settings.WindowRules.Count} 条，放行名单 {_settings.PassThroughWindows.Count} 条",
            $"闸门：{GateName(_foregroundGate)}，语义闸门装={InputDiagnostics.YesNo(_gateArmed)}，代数={_foregroundSerial}，"
                + $"焦点询问={(_unansweredProbeSince == 0 ? "无" : $"悬着 {Math.Max(0, tick - _unansweredProbeSince)} ms")}",
            _lastFocusAnswerTick == 0
                ? "上次焦点判定：还没问过"
                : $"上次焦点判定：{_lastFocusAnswer}，代数 {_lastFocusAnswerSerial}，{Math.Max(0, tick - _lastFocusAnswerTick)} ms 前",
            $"档位记账：进表={DescribeMode(_held)}，顶上={DescribeMode(_forced)}，"
                + $"顶着窗口={(_forcedWindow == 0 ? "无" : WindowInfo.Describe(_forcedWindow))}",
            $"此刻前台：{WindowInfo.Describe(foreground)}，看不见={(unseen ? unseenWhy : "否")}，"
                + $"规则={(rule is null ? "无" : rule.Token)}，放行名单={(passThrough ? "命中" : "未命中")}，"
                + $"最近用户前台={WindowInfo.Describe(_lastUserForeground)}",
            $"候选窗：可见={InputDiagnostics.YesNo(_candidates.Visible)}",
            $"最近一次按键：{DescribeLastKey(tick)}",
            $"物理修饰键：{InputDiagnostics.DescribePhysicalModifiers(InputDiagnostics.IsPhysicallyDown)}；"
                + $"CapsLock={((Native.GetKeyState((int)Native.VK_CAPITAL) & 1) != 0 ? "开" : "关")}",
        };
        details.AddRange(_hook.DescribeState(tick));
        InputLog.WriteSnapshot(now, $"卡住诊断：{trigger}，采集现场快照", details, InputLog.RecentSnapshot());
    }

    private string DescribeLastKey(long tick) => _lastKeyTick == 0
        ? "还没有按键"
        : $"{Math.Max(0, tick - _lastKeyTick)} ms 前，{_lastKeyPath}；吞键={InputDiagnostics.YesNo(_lastKeyConsume)}，"
            + $"上屏={InputDiagnostics.YesNo(_lastKeyCommit)}，组码中={InputDiagnostics.YesNo(_lastKeyComposing)}";

    private static string DescribeSource(CandidateSource? source) => source switch
    {
        CandidateSource.Wubi => "五笔",
        CandidateSource.Pinyin => "拼音",
        _ => "混合",
    };

    private static string BindingText(KeyBinding binding) => binding.IsNone ? "未绑定" : binding.Token;

    private static string DescribeMode(InputMode? mode) => mode switch
    {
        InputMode.English => "英文",
        InputMode.Wubi => "五笔",
        InputMode.Pinyin => "拼音",
        InputMode.Mixed => "混合",
        _ => "无",
    };

    /// <summary>语音输入「按住说话」的 keyup 在钩子里靠它收尾；顺带清掉组合键切换键的「还按着」记号。</summary>
    private void OnKeyUp(KeyEvent key)
    {
        if (key.Vk == _toggleComboVk)
        {
            _toggleComboVk = 0;
        }

        _voice.OnKeyUp(key);
    }

    /// <summary>排查用：组合键形态的中英切换键被按下，按住不放的自动连发不算新的一下。</summary>
    private void NoteToggleCombo(KeyEvent key)
    {
        var binding = _settings.EnglishToggle;
        if (!binding.Matches(key.Vk, key.Ctrl, key.Alt, key.Shift))
        {
            return;
        }

        var now = Environment.TickCount64;
        if (_toggleComboVk == key.Vk && now - _toggleComboAt < LowLevelKeyboardHook.RepeatGapMs)
        {
            // 自动连发每次都刷新时刻：长按超过间隔也不会被当成新的一下。
            _toggleComboAt = now;
            return;
        }

        _toggleComboVk = key.Vk;
        _toggleComboAt = now;
        NoteToggleBurst(now);
    }

    /// <summary>
    /// 中英切换键（按客户实际配置的绑定：单敲任意修饰键或任意组合键）又按了一下：
    /// 连续几下凑满一轮就安排采集现场快照。触发文字写明配置的是哪个键。
    /// </summary>
    private void NoteToggleBurst(long now)
    {
        if (_tapBurst.AddTap(now) is not { } burst)
        {
            return;
        }

        var trigger = $"中英切换键（{_settings.EnglishToggle.Display}）连续 {burst.Taps} 次（间隔 {string.Join("/", burst.GapsMs)} ms）";
        Post(() => CollectStuckSnapshot(trigger));
    }

    private void CommitVoiceText(string text)
    {
        if (ShouldPasteOnRemote())
        {
            VoiceLog.Write("远程控制窗口：改用剪贴板粘贴上屏。");
            _clipboardPaster.Paste(text);
            return;
        }

        TextInserter.SendText(text);
    }

    /// <summary>见 <see cref="Program.PrefersClipboardForVoice"/>：闸门快照 + 此刻前台的程序名一起判。</summary>
    private bool ShouldPasteOnRemote() =>
        Program.PrefersClipboardForVoice(
            _foregroundGate == ForegroundGate.PassThrough && _remotePassThrough,
            WindowInfo.ExeName(Native.GetForegroundWindow()));

    private void Apply(KeyDecision decision)
    {
        if (decision.CommitText is { Length: > 0 } text)
        {
            TextInserter.SendText(text);
        }

        RequestRefresh();
    }

    /// <summary>
    /// 快打时消息队列里会压着一串刷新，每条都跑一遍测宽、定位、重绘就全堆在主线程上。
    /// 队列里已经有一条就不再加，执行时现读最新状态，中间那几码的刷新直接合并掉。
    /// </summary>
    private void RequestRefresh()
    {
        if (_refreshPending)
        {
            return;
        }

        _refreshPending = true;
        Post(() =>
        {
            _refreshPending = false;
            if (_controller.IsComposing)
            {
                ShowCandidates();
            }
            else
            {
                _candidates.HideComposition();
            }

            SyncStatus();
        });
    }

    private void ShowCandidates() =>
        _candidates.ShowComposition(
            _controller.Buffer, _controller.Candidates, _controller.Page, _controller.Pages);

    private void ShowSymbols()
    {
        _candidates.HideComposition();
        _symbolHideSerial++;
        _symbols ??= new SymbolForm();
        _symbols.ShowAt(_settings.SymbolPanelPlacement);
    }

    /// <summary>点符号面板外（包括桌面空白处）就收起；面板不激活，没有失活事件可等。</summary>
    private void OnGlobalMouseDown(int x, int y)
    {
        if (_symbols is not { Visible: true } symbols || symbols.Bounds.Contains(x, y))
        {
            return;
        }

        var serial = ++_symbolHideSerial;
        Post(() =>
        {
            if (serial == _symbolHideSerial && _symbols is { Visible: true })
            {
                _symbols.Hide();
            }
        });
    }

    /// <summary>
    /// 焦点在设置界面上时钩子一律放行：按键录入框要接的那个键不能先被钩子吞掉。
    /// 判据取前台窗口而不是「对话框开着」——模态框挡不住 Alt+Tab，
    /// 切到别的程序还照抄放行，就会顺手把那边的输入档、标点档改掉。
    /// </summary>
    private void ShowSettings()
    {
        if (_settingsForm is not null)
        {
            _settingsForm.Activate();
            return;
        }

        _candidates.HideComposition();
        _symbols?.Hide();
        _voice.Cancel("打开设置");
        try
        {
            using var dialog = new SettingsForm(
                _settings, _hasPinyin, WindowInfo.ExeName(_lastUserForeground), _controller.Peek, _voiceKey);
            _settingsForm = dialog;
            _hook.CaptureOwner = dialog.Handle;
            if (dialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            _settings = dialog.Settings;
            try
            {
                _settings.Save();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    dialog,
                    $"设置没能写入 {AppSettings.FilePath}：{ex.Message}\n本次改动只在当前这次运行里有效。",
                    "Bob 五笔");
            }

            var key = dialog.ApiKey;
            if (key != _voiceKey)
            {
                _voiceKey = key;
                try
                {
                    VoiceCredential.Save(key);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    MessageBox.Show(
                        dialog,
                        $"API Key 没能写入 {VoiceCredential.FilePath}：{ex.Message}\n本次改动只在当前这次运行里有效。",
                        "Bob 五笔");
                }
            }

            ApplySettings();
        }
        finally
        {
            _hook.CaptureOwner = 0;
            _settingsForm = null;
        }
    }

    /// <summary>不当场生效的只有启动档位和启动标点档，其余立刻接上。</summary>
    private void ApplySettings()
    {
        _controller.Settings = _settings;
        _controller.PageSize = _settings.PageSize;
        _controller.WubiWordOrders = _settings.WordOrders;
        _controller.PinyinWordOrders = _settings.PinyinWordOrders;
        _candidates.Placement = _settings.CandidatePlacement;
        _hook.TapKey = TapKeyOf(_settings.EnglishToggle);
        _tapBurst.Reset();
        _tapPoller.Reset();
        _comboPoller.Reset();
        _toggleComboVk = 0;
        _voice.Configure(_settings, _voiceKey);
        // 规则表刚改完就得对得上：刚切回来的那个程序可能正是这轮加进表里或从表里删掉的那个。
        // 拿真正的前台窗口重算，别替已经切走的窗口扳闸门。
        OnForegroundChanged(Native.GetForegroundWindow());

        SyncStatus();
    }

    private void SyncStatus()
    {
        // 圆点只看控制器现在的状态，左 Shift 单敲切的英文档这里会跟着亮。
        foreach (var item in _modeItems)
        {
            item.Image = (InputMode)item.Tag! == CurrentMode ? RadioOn : RadioOff;
        }

        foreach (var item in _punctItems)
        {
            item.Image = (bool)item.Tag! == _controller.ChinesePunctuation ? RadioOn : RadioOff;
        }

        _enabledItem.Checked = _controller.Enabled;
        RefreshVoiceGate();

        var trayText = !_controller.Enabled
            ? "Bob 五笔（已停用）"
            : _controller.ChineseMode ? "Bob 五笔" : "Bob 五笔（英文）";
        if (trayText == _trayText)
        {
            return;
        }

        _trayText = trayText;
        _tray.Text = trayText;
        _tray.Icon = !_controller.Enabled ? _iconDisabled
            : _controller.ChineseMode ? _iconChinese : _iconEnglish;
        if (!_controller.Enabled)
        {
            _controller.Reset();
            _candidates.HideComposition();
            _voice.Cancel("停用输入法");
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _startupUpdate.Dispose();
            _tapPollTimer.Stop();
            _tapPollTimer.Dispose();
            _hook.Dispose();
            _voice.Dispose();
            _clipboardPaster.Dispose();
            _focus.Dispose();
            _tray.Dispose();
            _menu.Dispose();
            _candidates.Dispose();
            _symbols?.Dispose();
            _quit.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal static class Program
{
    /// <summary>
    /// 这段语音文字要不要走剪贴板粘贴：看的是「此刻前台是不是远程控制软件的查看窗口」，
    /// 而不是闸门快照。闸门是换前台那一刻判的，查看端窗口自报最小化/不可见时会判成隐藏前台、
    /// 顺手把 remotePassThrough 清掉，语音说完就没法用快照决定了。
    /// 现取前台再认一次程序名，认得出来就按查看端处理。
    /// </summary>
    internal static bool PrefersClipboardForVoice(bool gateIsRemotePassThrough, string? foregroundExe) =>
        gateIsRemotePassThrough || RemoteViewer.IsViewer(foregroundExe);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--check"))
        {
            return SelfCheck.Run(args);
        }

        // 自动更新由计划任务或启动触发调用，跑完就退，不占单实例互斥，也不弹任何窗口。
        if (args.Contains(UpdateTask.AutoUpdateArgument))
        {
            return AutoUpdater.Run();
        }

        if (args.Contains(UpdateTask.RegisterArgument))
        {
            return UpdateTask.RegisterCli();
        }

        using var mutex = new Mutex(true, @"Local\BobIme.Shell", out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show("Bob 五笔已经在运行了，请先到托盘退出。", "Bob 五笔");
            return 0;
        }

        // 每次启动在两份排查日志里各记一行当前构建，换一台机器看日志时先知道跑的是哪个版本。
        var startup = $"启动：Bob 五笔 {UpdateChecker.CurrentBuild()}";
        VoiceLog.Write(startup);
        InputLog.Write(startup);

        var dictPath = ResolveDictPath(args);
        if (dictPath is null)
        {
            MessageBox.Show(
                $"找不到码表文件。查找顺序：BOBIME_DICT 环境变量、{ImeApplicationContext.DictArgPrefix}<路径>、{DefaultDictPath}",
                "Bob 五笔");
            return 1;
        }

        try
        {
            var tables = new List<CodeTable> { CodeTableLoader.LoadFromFile(dictPath) };
            var pinyinPath = ResolvePinyinPath(args);
            if (pinyinPath is not null)
            {
                tables.Add(CodeTableLoader.LoadFromFile(pinyinPath, CodeTableFormat.Pinyin));
            }

            ApplicationConfiguration.Initialize();
            Application.Run(new ImeApplicationContext(tables, AppSettings.Load()));
            return 0;
        }
        catch (Exception ex)
        {
            // 常驻后台进程崩了不会有任何提示，这里必须把原因显示出来。
            MessageBox.Show($"启动失败：{ex.Message}", "Bob 五笔");
            return 1;
        }
    }

    internal static string DefaultDictPath => Path.Combine(AppContext.BaseDirectory, "dict", "jidian86.tsv");

    internal static string DefaultPinyinPath => Path.Combine(AppContext.BaseDirectory, "dict", "pinyin_base.tsv");

    internal static string? ResolveDictPath(string[] args) =>
        Resolve(args, "BOBIME_DICT", ImeApplicationContext.DictArgPrefix, DefaultDictPath);

    internal static string? ResolvePinyinPath(string[] args) =>
        Resolve(args, "BOBIME_PINYIN", "--pinyin=", DefaultPinyinPath);

    private static string? Resolve(string[] args, string envVar, string argPrefix, string defaultPath)
    {
        if (Exists(Environment.GetEnvironmentVariable(envVar)))
        {
            return Environment.GetEnvironmentVariable(envVar);
        }

        var fromArgs = args.FirstOrDefault(a => a.StartsWith(argPrefix, StringComparison.Ordinal));
        if (fromArgs is not null)
        {
            var path = fromArgs[argPrefix.Length..];
            if (Exists(path))
            {
                return path;
            }
        }

        return Exists(defaultPath) ? defaultPath : null;
    }

    private static bool Exists(string? path) => path is { Length: > 0 } && File.Exists(path);
}
