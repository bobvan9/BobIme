using System.Text.Json;
using System.Text.Json.Serialization;
using BobIme.Core;
using BobIme.Shell.Translate;

namespace BobIme.Shell;

/// <summary>翻页键方案：编码途中用来翻页的那对键，四选一。</summary>
public enum PageKeySet
{
    Brackets,
    MinusEqual,
    PageUpDown,
    LeftRight,
}

/// <summary>符号面板出现的位置。</summary>
public enum PanelPlacement
{
    Center,
    Caret,
}

/// <summary>候选窗摆在哪儿：贴着正在打字的光标、跟着鼠标，或者钉在桌面右下角。</summary>
public enum CandidatePlacement
{
    Caret,
    Mouse,
    BottomRight,
}

public static class CandidatePlacementInfo
{
    public static string Display(this CandidatePlacement placement) => placement switch
    {
        CandidatePlacement.Mouse => "跟随鼠标",
        CandidatePlacement.BottomRight => "桌面右下角",
        _ => "跟随输入光标",
    };
}

public static class PageKeySetInfo
{
    private static readonly (uint Prev, uint Next)[] Pairs =
    [
        (0xDB, 0xDD), // [ ]
        (0xBD, 0xBB), // - =
        (0x21, 0x22), // PageUp PageDown
        (0x25, 0x27), // ← →
    ];

    public static uint Prev(this PageKeySet set) => Pairs[(int)set].Prev;

    public static uint Next(this PageKeySet set) => Pairs[(int)set].Next;

    public static string Display(this PageKeySet set) => set switch
    {
        PageKeySet.MinusEqual => "- 和 =",
        PageKeySet.PageUpDown => "PageUp 和 PageDown",
        PageKeySet.LeftRight => "← 和 →",
        _ => "[ 和 ]",
    };
}

/// <summary>语音输入按一下触发键之后怎么走：按住说话松开结束，还是按一下开始、再按一下结束。</summary>
public enum VoiceTriggerMode
{
    Hold,
    Toggle,
}

/// <summary>语音识别结果什么时候上屏：说完一整句再送，还是边说边把已经定稿的句子送出去。</summary>
public enum VoiceOutputMode
{
    Whole,
    Live,
}

/// <summary>截图翻译走哪套引擎：豆包多模态（截图直接发豆包），还是本机 OCR 认出文字再交给云端文本翻译。</summary>
public enum TranslateEngine
{
    Doubao,
    LocalOcr,
}

/// <summary>本机 OCR 路线用的云端文本翻译服务：必应网页翻译（免 Key，用必应翻译网页自己的接口）、微软翻译、讯飞机器翻译。</summary>
public enum TranslateTextProvider
{
    Microsoft,
    Xfyun,
    Bing,
}

/// <summary>
/// 一个可绑定的按键。三种形态：带修饰键的组合（<c>Ctrl+.</c>）、单敲一个修饰键
/// （按住期间没碰过别的键才算，用来承接原来「左 Shift 单敲切中英」），
/// 还有不带修饰键的单键（<c>K</c>、<c>F2</c>，语音输入的触发键常这么绑）。
/// </summary>
public readonly record struct KeyBinding
{
    public static readonly KeyBinding None = default;

    /// <summary>0 表示不绑定；<see cref="Tap"/> 为真时这里是修饰键的虚拟键码。</summary>
    public uint Vk { get; init; }

    public bool Ctrl { get; init; }

    public bool Alt { get; init; }

    public bool Shift { get; init; }

    /// <summary>单敲形态：不等组合键，等那个修饰键自己抬起。</summary>
    public bool Tap { get; init; }

    public bool IsNone => Vk == 0;

    public bool IsTap => Tap && !IsNone;

    public bool IsCombo => !Tap && !IsNone;

    /// <summary>
    /// 带 Alt 但不带 Ctrl 的组合键（可以再带 Shift）：按下时系统会把 Alt 当菜单键，目标程序只看见 Alt 就会进菜单。
    /// </summary>
    public bool IsPlainAltCombo => IsCombo && Alt && !Ctrl;

    /// <summary>带 Shift 的那种 Alt 组合键：要先等 Shift 按完，不能一看到 Shift 就把 Alt 放给目标程序。</summary>
    public bool IsShiftedPlainAltCombo => IsPlainAltCombo && Shift;

    public static KeyBinding Combo(uint vk, bool ctrl = false, bool alt = false, bool shift = false) =>
        new() { Vk = vk, Ctrl = ctrl, Alt = alt, Shift = shift };

    public static KeyBinding TapOf(uint modifierVk) => new() { Vk = modifierVk, Tap = true };

    /// <summary>录入框里单按修饰键要走「抬起才算」那条路，不在组合键里判。</summary>
    public static bool IsModifierKey(uint vk) => vk is >= 0xA0 and <= 0xA5;

    /// <summary>
    /// 把 WinForms 的一次按键翻译成组合键；不成形的（裸键、单修饰键）返回 <c>null</c>，
    /// 由录入框决定是提示还是要不要记成单敲。
    /// </summary>
    public static KeyBinding? FromKeyData(Keys keyData)
    {
        var vk = (uint)(keyData & Keys.KeyCode);
        // 通用的 VK_SHIFT/VK_CONTROL/VK_MENU 跟左右分开的修饰键一样不收，它们只能作单敲。
        if (IsModifierKey(vk) || vk is 0x10 or 0x11 or 0x12)
        {
            return null;
        }

        var ctrl = keyData.HasFlag(Keys.Control);
        var alt = keyData.HasFlag(Keys.Alt);
        var shift = keyData.HasFlag(Keys.Shift);
        return ctrl || alt || shift ? Combo(vk, ctrl, alt, shift) : null;
    }

    /// <summary>
    /// WinForms 的 KeyDown/KeyUp 碰修饰键只报通用的 VK_SHIFT/VK_CONTROL/VK_MENU（0x10/0x11/0x12），
    /// 分不出左右；左右藏在原始消息里：右 Shift 是扫描码 0x36（不带扩展位），
    /// 右 Ctrl、右 Alt 带扩展位（lParam bit 24）。不是修饰键返回 0，本来就是 0xA0–0xA5 的原样返回。
    /// </summary>
    public static uint ModifierVkOf(uint vk, nint lParam)
    {
        if (IsModifierKey(vk))
        {
            return vk;
        }

        var scan = ((ulong)lParam >> 16) & 0xFF;
        var extended = ((ulong)lParam & (1UL << 24)) != 0;
        return vk switch
        {
            0x10 => scan == 0x36 ? 0xA1u : 0xA0u,
            0x11 => extended ? 0xA3u : 0xA2u,
            0x12 => extended ? 0xA5u : 0xA4u,
            _ => 0u,
        };
    }

    /// <summary>组合键形态才在这里判；单敲形态由钩子在抬起时判，压根没有 <see cref="KeyEvent"/>。</summary>
    public bool Matches(uint vk, bool ctrl, bool alt, bool shift) =>
        IsCombo && vk == Vk && ctrl == Ctrl && alt == Alt && shift == Shift;

    /// <summary>写进 JSON 的短记号，例如 <c>ctrl+.</c>、<c>tap:lshift</c>；不绑定写成空串。</summary>
    public string Token => IsNone ? "" : IsTap ? $"tap:{KeyToken(Vk)}"
        : $"{(Ctrl ? "ctrl+" : "")}{(Alt ? "alt+" : "")}{(Shift ? "shift+" : "")}{KeyToken(Vk)}";

    /// <summary>界面上给人看的样子。</summary>
    public string Display
    {
        get
        {
            if (IsNone)
            {
                return "未绑定";
            }

            if (IsTap)
            {
                return $"{KeyDisplay(Vk)} 单敲";
            }

            var mods = new List<string>(3);
            if (Ctrl) mods.Add("Ctrl");
            if (Alt) mods.Add("Alt");
            if (Shift) mods.Add("Shift");
            return string.Join(" + ", [.. mods, KeyDisplay(Vk)]);
        }
    }

    public static bool TryParse(string? text, out KeyBinding binding)
    {
        binding = None;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var value = text.Trim();
        if (value.StartsWith("tap:", StringComparison.OrdinalIgnoreCase))
        {
            var modifier = KeyFromToken(value[4..]);
            if (modifier is null || !IsModifierKey(modifier.Value))
            {
                return false;
            }

            binding = TapOf(modifier.Value);
            return true;
        }

        var parts = value.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var vk = KeyFromToken(parts[^1]);
        // 修饰键只认左右分开的那六个（能作单敲），通用的 Shift/Ctrl/Alt 键码和纯修饰键一样不收。
        if (vk is null || IsModifierKey(vk.Value) || vk.Value is 0x10 or 0x11 or 0x12)
        {
            return false;
        }

        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl": binding = binding with { Ctrl = true }; break;
                case "alt": binding = binding with { Alt = true }; break;
                case "shift": binding = binding with { Shift = true }; break;
                default: return false;
            }
        }

        binding = binding with { Vk = vk.Value };
        return true;
    }

    private static string KeyToken(uint vk) => vk switch
    {
        >= 0x41 and <= 0x5A => ((char)('a' + vk - 0x41)).ToString(),
        >= 0x30 and <= 0x39 => ((char)('0' + vk - 0x30)).ToString(),
        >= 0x60 and <= 0x69 => $"num{vk - 0x60}",
        >= 0x70 and <= 0x7B => $"f{vk - 0x6F}",
        _ => KeyTable.Token(vk),
    };

    private static string KeyDisplay(uint vk) => vk switch
    {
        >= 0x41 and <= 0x5A => ((char)('A' + vk - 0x41)).ToString(),
        >= 0x30 and <= 0x39 => ((char)('0' + vk - 0x30)).ToString(),
        >= 0x60 and <= 0x69 => $"小键盘{vk - 0x60}",
        >= 0x70 and <= 0x7B => $"F{vk - 0x6F}",
        0xA0 => "左 Shift",
        0xA1 => "右 Shift",
        0xA2 => "左 Ctrl",
        0xA3 => "右 Ctrl",
        0xA4 => "左 Alt",
        0xA5 => "右 Alt",
        _ => KeyTable.Display(vk),
    };

    private static uint? KeyFromToken(string token)
    {
        if (token.Length == 1)
        {
            var c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z')
            {
                return 0x41 + (uint)(c - 'A');
            }

            if (c is >= '0' and <= '9')
            {
                return 0x30 + (uint)(c - '0');
            }
        }

        if (token.Length is 2 or 3 && (token[0] is 'f' or 'F')
            && int.TryParse(token[1..], out var function) && function is >= 1 and <= 12)
        {
            return 0x70 + (uint)(function - 1);
        }

        if (token.Length == 4 && token.StartsWith("num", StringComparison.OrdinalIgnoreCase)
            && token[3] is >= '0' and <= '9')
        {
            return 0x60 + (uint)(token[3] - '0');
        }

        return KeyTable.FromToken(token.ToLowerInvariant());
    }
}

/// <summary>虚拟键码与短记号、显示名的对照，只收字母数字和 F 键之外的那些。</summary>
internal static class KeyTable
{
    private static readonly (uint Vk, string Token, string Display)[] Names =
    [
        (0x08, "backspace", "退格"),
        (0x09, "tab", "Tab"),
        (0x0D, "enter", "回车"),
        (0x10, "shift", "Shift"),
        (0x11, "ctrl", "Ctrl"),
        (0x12, "alt", "Alt"),
        (0x14, "caps", "大写锁定"),
        (0x1B, "esc", "Esc"),
        (0x20, "space", "空格"),
        (0x21, "pgup", "PageUp"),
        (0x22, "pgdn", "PageDown"),
        (0x23, "end", "End"),
        (0x24, "home", "Home"),
        (0x25, "left", "←"),
        (0x26, "up", "↑"),
        (0x27, "right", "→"),
        (0x28, "down", "↓"),
        (0x2D, "insert", "Insert"),
        (0x2E, "delete", "Delete"),
        (0x6F, "divide", "小键盘/"),
        (0x90, "numlock", "数字锁定"),
        (0x91, "scrolllock", "滚动锁定"),
        (0xBA, ";", ";"),
        (0xBB, "=", "="),
        (0xBC, ",", ","),
        (0xBD, "-", "-"),
        (0xBE, ".", "."),
        (0xBF, "/", "/"),
        (0xC0, "`", "`"),
        (0xDB, "[", "["),
        (0xDC, "\\", "\\"),
        (0xDD, "]", "]"),
        (0xDE, "'", "'"),
        (0xA0, "lshift", "左 Shift"),
        (0xA1, "rshift", "右 Shift"),
        (0xA2, "lctrl", "左 Ctrl"),
        (0xA3, "rctrl", "右 Ctrl"),
        (0xA4, "lalt", "左 Alt"),
        (0xA5, "ralt", "右 Alt"),
    ];

    public static string Token(uint vk)
    {
        var hit = Names.FirstOrDefault(n => n.Vk == vk);
        return hit.Vk == 0 ? $"vk{vk:X2}" : hit.Token;
    }

    public static string Display(uint vk)
    {
        var hit = Names.FirstOrDefault(n => n.Vk == vk);
        return hit.Vk == 0 ? $"0x{vk:X2}" : hit.Display;
    }

    public static uint? FromToken(string token)
    {
        foreach (var (vk, name, _) in Names)
        {
            if (name == token)
            {
                return vk;
            }
        }

        if (token.StartsWith("vk", StringComparison.Ordinal) && token.Length == 4
            && uint.TryParse(token[2..], System.Globalization.NumberStyles.HexNumber, null, out var raw))
        {
            return raw;
        }

        return null;
    }
}

/// <summary>
/// 托盘「设置…」读写的那份配置，落在 <c>%APPDATA%\BobIme\settings.json</c>。
/// 读的时候一律容错：文件没了、坏了、值离谱，都退回默认，不让常驻进程起不来。
/// </summary>
public sealed class AppSettings
{
    private const int MinPageSize = 3;
    private const int MaxPageSize = 9;

    /// <summary>下次启动时用的输入档；改完不当场生效，档位本身随时能在托盘菜单切。</summary>
    public InputMode StartupMode { get; set; } = InputMode.Mixed;

    /// <summary>下次启动时标点档开在哪一头。</summary>
    public bool ChinesePunctuation { get; set; } = true;

    /// <summary>
    /// 按中英切换键切到英文时，手上还没组的编码原样上屏（打了一半的 <c>qqw</c> 就送出 <c>qqw</c>）；
    /// 关掉等于丢掉。默认开着。
    /// </summary>
    public bool EnglishToggleCommitsCode { get; set; } = true;

    /// <summary>切中文/英文模式，默认沿用左 Shift 单敲。</summary>
    public KeyBinding EnglishToggle { get; set; } = KeyBinding.TapOf(0xA0);

    /// <summary>切中文/英文标点，默认 Ctrl+.（和微软拼音一致）。</summary>
    public KeyBinding PunctuationToggle { get; set; } = KeyBinding.Combo(0xBE, ctrl: true);

    /// <summary>启用/停用整个输入法，默认 Ctrl+Space。</summary>
    public KeyBinding EnabledToggle { get; set; } = KeyBinding.Combo(0x20, ctrl: true);

    /// <summary>语音输入总开关，默认关着：开了还得自己填 API Key 才能用，不认识的人不会误触。</summary>
    public bool VoiceEnabled { get; set; }

    /// <summary>语音输入的触发键，默认左 Ctrl 单敲（按住左 Ctrl 说话）。</summary>
    public KeyBinding VoiceTrigger { get; set; } = KeyBinding.TapOf(0xA2);

    /// <summary>按住说话还是按一下切换，默认按住。</summary>
    public VoiceTriggerMode VoiceTriggerMode { get; set; } = VoiceTriggerMode.Hold;

    /// <summary>整句出字还是边说边出，默认整句。</summary>
    public VoiceOutputMode VoiceOutputMode { get; set; } = VoiceOutputMode.Whole;

    /// <summary>语义顺滑（豆包参数 <c>enable_ddc</c>）：去掉语气词、停顿词和重复词，默认关。</summary>
    public bool VoiceSmooth { get; set; }

    /// <summary>豆包语音的资源 ID，跟着控制台里开通的那档走。</summary>
    public string VoiceResourceId { get; set; } = AppSettings.DefaultVoiceResourceId;

    public const string DefaultVoiceResourceId = "volc.seedasr.sauc.duration";

    /// <summary>翻译总开关，默认关着：和语音一样，开了还得自己填所选引擎的凭据才能用。</summary>
    public bool TranslateEnabled { get; set; }

    /// <summary>翻译引擎：默认豆包（截图整张发给豆包）；本机 OCR 是先用本机 PaddleOCR 认出文字再交给下面的文本翻译服务。</summary>
    public TranslateEngine TranslateEngine { get; set; } = TranslateEngine.Doubao;

    /// <summary>本机 OCR 路线发文字给哪家翻译：默认微软翻译（Azure AI Translator），可选讯飞机器翻译（新）或免 Key 的必应网页翻译。</summary>
    public TranslateTextProvider TranslateTextProvider { get; set; } = TranslateTextProvider.Microsoft;

    /// <summary>截图翻译的快捷键，默认 Ctrl+Alt+A。</summary>
    public KeyBinding TranslateScreenshotKey { get; set; } = KeyBinding.Combo(0x41, ctrl: true, alt: true);

    /// <summary>翻译窗口的快捷键，默认 Ctrl+Alt+T。</summary>
    public KeyBinding TranslateWindowKey { get; set; } = KeyBinding.Combo(0x54, ctrl: true, alt: true);

    /// <summary>译成什么语言：<c>auto</c>（中文译成英文、其他译成中文）或语言代码，见 <see cref="TranslateProtocol"/>。</summary>
    public string TranslateTarget { get; set; } = TranslateProtocol.AutoTarget;

    /// <summary>截图翻译结果层的最小字号（磅），默认 10，可在设置里自行调整；结果层按返回字数放大到填满选区（上不封顶），缩到该字号仍放不下才滚动。</summary>
    public int TranslateOverlayFontPt { get; set; } = TranslateLayout.DefaultOverlayFontPt;

    /// <summary>本机翻译接口（给 BkCAD 等本机软件调用）：默认开着，但要「启用翻译」也开着才在 127.0.0.1 上监听。</summary>
    public bool TranslateApiEnabled { get; set; } = true;

    /// <summary>本机翻译接口监听的端口，默认 17628，可设 1024–65535。</summary>
    public int TranslateApiPort { get; set; } = DefaultTranslateApiPort;

    public const int DefaultTranslateApiPort = 17628;
    public const int MinTranslateApiPort = 1024;
    public const int MaxTranslateApiPort = 65535;

    /// <summary>候选窗每页几条，1–9 的数字键按这个数选词。</summary>
    public int PageSize { get; set; } = 9;

    public PageKeySet PageKeys { get; set; } = PageKeySet.Brackets;

    /// <summary>候选窗的位置。默认贴光标，取不到光标才退到鼠标。</summary>
    public CandidatePlacement CandidatePlacement { get; set; } = CandidatePlacement.Caret;

    public PanelPlacement SymbolPanelPlacement { get; set; } = PanelPlacement.Center;

    /// <summary>托盘图标双击开符号面板，默认关着，免得误碰。</summary>
    public bool TrayDoubleClickOpensSymbols { get; set; }

    /// <summary>
    /// 「按程序定档」规则表：程序获得焦点时先切到哪一档，空表等于没这个功能。
    /// 中文档只把中文模式打开，码表档仍旧用当前那一档。
    /// 勾了整窗放行的那一条不切档：那个程序在前台时键盘钩子一个键都不碰，留给占用切换快捷键的游戏。
    /// 存成 <c>"wow.exe:english"</c> 这种短记号，放行再缀一个 <c>+pass</c>；
    /// 比对范围和条数上限见 <see cref="WindowRule.Normalize"/>。
    /// </summary>
    public List<WindowRule> WindowRules { get; set; } = [];

    /// <summary>
    /// 五笔那一套词序规则：某个编码的候选按这里给的次序先出，没列出的照词库原本的次序排在后面，
    /// 只作用于五笔码表。空表等于没这个功能，存成 <c>"qqqq:金,狗狗"</c> 这种短记号，一行一条；
    /// 条数、词数和编码的取值范围见 <see cref="WordOrder.Normalize"/>。
    /// </summary>
    public List<WordOrder> WordOrders { get; set; } = [];

    /// <summary>
    /// 拼音那一套词序规则，只作用于拼音码表，和五笔那一套互不相干：
    /// 同一个编码两边各有一条规则也各按各的，<c>"gui:贵,鬼"</c> 这种记号写在哪个键里就归哪边。
    /// </summary>
    public List<WordOrder> PinyinWordOrders { get; set; } = [];

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BobIme", "settings.json");

    /// <summary>设置界面改的是副本，取消就丢掉，保存才拿这份覆盖回来。</summary>
    public AppSettings Clone() => new()
    {
        StartupMode = StartupMode,
        ChinesePunctuation = ChinesePunctuation,
        EnglishToggleCommitsCode = EnglishToggleCommitsCode,
        EnglishToggle = EnglishToggle,
        PunctuationToggle = PunctuationToggle,
        EnabledToggle = EnabledToggle,
        VoiceEnabled = VoiceEnabled,
        VoiceTrigger = VoiceTrigger,
        VoiceTriggerMode = VoiceTriggerMode,
        VoiceOutputMode = VoiceOutputMode,
        VoiceSmooth = VoiceSmooth,
        VoiceResourceId = VoiceResourceId,
        TranslateEnabled = TranslateEnabled,
        TranslateEngine = TranslateEngine,
        TranslateTextProvider = TranslateTextProvider,
        TranslateScreenshotKey = TranslateScreenshotKey,
        TranslateWindowKey = TranslateWindowKey,
        TranslateTarget = TranslateTarget,
        TranslateOverlayFontPt = TranslateOverlayFontPt,
        TranslateApiEnabled = TranslateApiEnabled,
        TranslateApiPort = TranslateApiPort,
        PageSize = PageSize,
        PageKeys = PageKeys,
        CandidatePlacement = CandidatePlacement,
        SymbolPanelPlacement = SymbolPanelPlacement,
        TrayDoubleClickOpensSymbols = TrayDoubleClickOpensSymbols,
        // 名单要是共享同一个列表，设置界面里删一条就会当场改掉正在生效的那份。
        WindowRules = [.. WindowRules],
        WordOrders = [.. WordOrders],
        PinyinWordOrders = [.. PinyinWordOrders],
    };

    public static AppSettings Load(string? path = null)
    {
        try
        {
            path ??= FilePath;
            if (!File.Exists(path))
            {
                return new AppSettings();
            }

            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions)
                ?? new AppSettings();
            loaded.Normalized();
            return loaded;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public void Save(string? path = null)
    {
        Normalized();
        path ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    /// <summary>
    /// 导入用的读法：读不到、JSON 坏了、或者根本不是这份配置，都返回 false。
    /// <see cref="Load"/> 是给常驻进程兜底用的，坏了静默退回默认值；导入得能说出「这份不对」，不能悄悄换成默认。
    /// </summary>
    public static bool TryLoadFrom(string path, out AppSettings settings)
    {
        settings = new AppSettings();
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        // 随便一份 json 都能反序列化成「全是默认值的那一份」，先认一个只有我们才写的属性名。
        // 手改的精简文件只会留几项，所以任意一项对上就算这份配置。
        string[] markers = ["startupMode", "chinesePunctuation", "englishToggle", "windowRules", "wordOrders", "translateEnabled", "translateOverlayFontPt", "translateApiEnabled"];
        if (!markers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        try
        {
            settings = JsonSerializer.Deserialize<AppSettings>(text, JsonOptions) ?? new AppSettings();
        }
        catch (JsonException)
        {
            return false;
        }

        settings.Normalized();
        return true;
    }

    /// <summary>手改过的 JSON 里越界值夹回可用范围。</summary>
    public AppSettings Normalized()
    {
        PageSize = Math.Clamp(PageSize, MinPageSize, MaxPageSize);
        if (!Enum.IsDefined(PageKeys))
        {
            PageKeys = PageKeySet.Brackets;
        }

        if (!Enum.IsDefined(CandidatePlacement))
        {
            CandidatePlacement = CandidatePlacement.Caret;
        }

        if (!Enum.IsDefined(SymbolPanelPlacement))
        {
            SymbolPanelPlacement = PanelPlacement.Center;
        }

        if (!Enum.IsDefined(VoiceTriggerMode))
        {
            VoiceTriggerMode = VoiceTriggerMode.Hold;
        }

        if (!Enum.IsDefined(VoiceOutputMode))
        {
            VoiceOutputMode = VoiceOutputMode.Whole;
        }

        if (!Enum.IsDefined(TranslateEngine))
        {
            TranslateEngine = TranslateEngine.Doubao;
        }

        if (!Enum.IsDefined(TranslateTextProvider))
        {
            TranslateTextProvider = TranslateTextProvider.Microsoft;
        }

        VoiceResourceId = string.IsNullOrWhiteSpace(VoiceResourceId)
            ? DefaultVoiceResourceId
            : VoiceResourceId.Trim();

        TranslateTarget = TranslateProtocol.NormalizeTarget(TranslateTarget);
        TranslateOverlayFontPt = TranslateLayout.ClampOverlayFontPt(TranslateOverlayFontPt);
        if (TranslateApiPort < MinTranslateApiPort || TranslateApiPort > MaxTranslateApiPort)
        {
            TranslateApiPort = DefaultTranslateApiPort;
        }

        WindowRules = [.. WindowRule.Normalize(WindowRules)];
        WordOrders = [.. WordOrder.Normalize(WordOrders)];
        PinyinWordOrders = [.. WordOrder.Normalize(PinyinWordOrders)];
        return this;
    }

    /// <summary>快捷键里有没有撞车，撞了返回那两名的中文名，给设置界面提示。语音输入、翻译开着才算占键。</summary>
    public (string First, string Second)? FindToggleConflict()
    {
        var all = new List<(string Name, KeyBinding Binding)>
        {
            ("切换中英输入", EnglishToggle),
            ("切换中英标点", PunctuationToggle),
            ("启用/停用输入法", EnabledToggle),
        };
        if (VoiceEnabled)
        {
            all.Add(("语音输入", VoiceTrigger));
        }

        if (TranslateEnabled)
        {
            all.Add(("截图翻译", TranslateScreenshotKey));
            all.Add(("翻译窗口", TranslateWindowKey));
        }

        for (var i = 0; i < all.Count; i++)
        {
            for (var j = i + 1; j < all.Count; j++)
            {
                if (!all[i].Binding.IsNone && all[i].Binding == all[j].Binding)
                {
                    return (all[i].Name, all[j].Name);
                }
            }
        }

        return null;
    }

    private static JsonSerializerOptions JsonOptions => new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new KeyBindingJsonConverter(), new WindowRuleJsonConverter(), new WordOrderJsonConverter() },
    };

    /// <summary>按键存成 <c>"ctrl+."</c> 这种短记号，手改文件时不用去查虚拟键码。</summary>
    private sealed class KeyBindingJsonConverter : JsonConverter<KeyBinding>
    {
        public override KeyBinding Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            KeyBinding.TryParse(text, out var binding);
            return binding;
        }

        public override void Write(Utf8JsonWriter writer, KeyBinding value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Token);
    }

    /// <summary>规则存成 <c>"wow.exe:english"</c> 一行一条，档位漏写按英文档。</summary>
    private sealed class WindowRuleJsonConverter : JsonConverter<WindowRule>
    {
        public override WindowRule Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String ? WindowRule.Parse(reader.GetString()) ?? Empty : Empty;

        public override void Write(Utf8JsonWriter writer, WindowRule value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Token);

        /// <summary>读不成形时给一条空名的，<see cref="WindowRule.Normalize"/> 会把空项丢掉。</summary>
        private static readonly WindowRule Empty = new("", WindowMode.English);
    }

    /// <summary>词序规则存成 <c>"qqqq:金,狗狗"</c> 一行一条，不成形的丢掉。</summary>
    private sealed class WordOrderJsonConverter : JsonConverter<WordOrder>
    {
        public override WordOrder Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String ? WordOrder.Parse(reader.GetString()) ?? Empty : Empty;

        public override void Write(Utf8JsonWriter writer, WordOrder value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Token);

        /// <summary>读不成形时给一条空码的，<see cref="WordOrder.Normalize"/> 会把空项丢掉。</summary>
        private static readonly WordOrder Empty = new("", []);
    }
}
