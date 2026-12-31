using System.Reflection;
using System.Text.Json;
using BobIme.Core;
using BobIme.Shell;
using BobIme.Shell.Interop;

namespace BobIme.Core.Tests;

/// <summary>设置模型、按键记号和按设置分发的按键判定。</summary>
public class SettingsTests
{
    private const uint OemMinus = 0xBD;
    private const uint OemEqual = 0xBB;
    private const uint OemOpen = 0xDB;
    private const uint OemPeriod = 0xBE;
    private const uint Backtick = 0xC0;
    private const uint F12 = 0x7B;

    [Theory]
    [InlineData(0xBE, true, false, false, "ctrl+.", "Ctrl + .")]
    [InlineData(0x20, true, false, false, "ctrl+space", "Ctrl + 空格")]
    [InlineData(0x41, true, false, true, "ctrl+shift+a", "Ctrl + Shift + A")]
    [InlineData(0x2E, true, true, false, "ctrl+alt+delete", "Ctrl + Alt + Delete")]
    [InlineData(0x70, false, true, false, "alt+f1", "Alt + F1")]
    [InlineData(0x61, true, false, false, "ctrl+num1", "Ctrl + 小键盘1")]
    public void Combo_WritesAndReadsItsToken(uint vk, bool ctrl, bool alt, bool shift, string token, string display)
    {
        var binding = KeyBinding.Combo(vk, ctrl, alt, shift);

        Assert.Equal(token, binding.Token);
        Assert.Equal(display, binding.Display);
        Assert.True(KeyBinding.TryParse(token, out var parsed));
        Assert.Equal(binding, parsed);
    }

    [Fact]
    public void TapBinding_KeepsOnlyTheModifier()
    {
        var binding = KeyBinding.TapOf(0xA0);

        Assert.True(binding.IsTap);
        Assert.False(binding.IsCombo);
        Assert.Equal("tap:lshift", binding.Token);
        Assert.Equal("左 Shift 单敲", binding.Display);
        Assert.Equal(binding, Parse("tap:lshift"));

        // 单敲形态没有组合键那一路，按键事件一律不匹配。
        Assert.False(binding.Matches(0xA0, false, false, false));
    }

    [Fact]
    public void TapBinding_RightAltRoundTrips()
    {
        var binding = KeyBinding.TapOf(0xA5);

        Assert.Equal("tap:ralt", binding.Token);
        Assert.Equal("右 Alt 单敲", binding.Display);
        Assert.Equal(binding, Parse("tap:ralt"));

        // 旧版录入框把单按 Alt 记成「Alt + Alt」：通用的 VK_MENU 不收，读回来当作没绑定。
        Assert.False(KeyBinding.TryParse("alt+alt", out var legacy));
        Assert.True(legacy.IsNone);
    }

    [Fact]
    public void None_IsStoredAsEmptyText()
    {
        Assert.Equal("", KeyBinding.None.Token);
        Assert.Equal("未绑定", KeyBinding.None.Display);
        Assert.True(KeyBinding.TryParse("", out var parsed));
        Assert.True(parsed.IsNone);
    }

    [Theory]
    [InlineData("ctrl")]
    [InlineData("ctrl+bogus")]
    [InlineData("ctrl+meta+p")]
    [InlineData("tap:space")]
    public void UnusableToken_IsRejected(string token) => Assert.False(KeyBinding.TryParse(token, out _));

    [Theory]
    [InlineData("f1", 0x70, "f1", "F1")]
    [InlineData("k", 0x4B, "k", "K")]
    public void BareKeyToken_IsAComboWithoutModifiers(string token, uint vk, string expectedToken, string expectedDisplay)
    {
        // 语音触发键才用裸单键：解析成不带修饰键的组合键，写回去还是同一个记号。
        Assert.True(KeyBinding.TryParse(token, out var parsed));
        Assert.Equal(KeyBinding.Combo(vk), parsed);
        Assert.True(parsed.IsCombo);
        Assert.Equal(expectedToken, parsed.Token);
        Assert.Equal(expectedDisplay, parsed.Display);
        Assert.True(parsed.Matches(vk, ctrl: false, alt: false, shift: false));
        Assert.False(parsed.Matches(vk, ctrl: true, alt: false, shift: false));
    }

    [Fact]
    public void VoiceSettings_DefaultToOffWithCtrlTapWholeSentence()
    {
        var settings = new AppSettings();

        Assert.False(settings.VoiceEnabled);
        Assert.Equal(KeyBinding.TapOf(0xA2), settings.VoiceTrigger);
        Assert.Equal(VoiceTriggerMode.Hold, settings.VoiceTriggerMode);
        Assert.Equal(VoiceOutputMode.Whole, settings.VoiceOutputMode);
        Assert.False(settings.VoiceSmooth);
        Assert.Equal(AppSettings.DefaultVoiceResourceId, settings.VoiceResourceId);
    }

    [Fact]
    public void VoiceSettings_SurviveAFileRoundTripWithoutTheKey()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-voice-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new AppSettings
            {
                VoiceEnabled = true,
                VoiceTrigger = KeyBinding.Combo(0x4B),
                VoiceTriggerMode = VoiceTriggerMode.Toggle,
                VoiceOutputMode = VoiceOutputMode.Live,
                VoiceSmooth = true,
                VoiceResourceId = "volc.seedasr.sauc.concurrent",
            };

            settings.Save(path);
            var loaded = AppSettings.Load(path);
            var text = File.ReadAllText(path);

            Assert.True(loaded.VoiceEnabled);
            Assert.Equal(settings.VoiceTrigger, loaded.VoiceTrigger);
            Assert.Equal(VoiceTriggerMode.Toggle, loaded.VoiceTriggerMode);
            Assert.Equal(VoiceOutputMode.Live, loaded.VoiceOutputMode);
            Assert.True(loaded.VoiceSmooth);
            Assert.Equal("volc.seedasr.sauc.concurrent", loaded.VoiceResourceId);

            // API Key 不在配置模型里，导出的文件里自然也没有它。
            Assert.DoesNotContain("apiKey", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("voiceKey", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("voice-key", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void VoiceSettings_HandEditedJunk_FallsBackToDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-voice-junk-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {"voiceEnabled": true, "voiceTrigger": "f2", "voiceTriggerMode": 99, "voiceOutputMode": 99, "voiceResourceId": "   "}
                """);
            var loaded = AppSettings.Load(path);

            Assert.True(loaded.VoiceEnabled);
            Assert.Equal(KeyBinding.Combo(0x71), loaded.VoiceTrigger);
            Assert.Equal(VoiceTriggerMode.Hold, loaded.VoiceTriggerMode);
            Assert.Equal(VoiceOutputMode.Whole, loaded.VoiceOutputMode);
            Assert.Equal(AppSettings.DefaultVoiceResourceId, loaded.VoiceResourceId);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void VoiceTrigger_CountsAsConflictOnlyWhenEnabled()
    {
        var settings = new AppSettings
        {
            EnabledToggle = KeyBinding.Combo(0x4B),
            VoiceTrigger = KeyBinding.Combo(0x4B),
        };

        // 语音没启用，触发键不占键；启用后跟停用热键撞车要报出来。
        Assert.False(settings.VoiceEnabled);
        Assert.Null(settings.FindToggleConflict());

        settings.VoiceEnabled = true;
        Assert.Equal(("启用/停用输入法", "语音输入"), settings.FindToggleConflict());

        // 语音不绑键时启用也不会撞。
        settings.VoiceTrigger = KeyBinding.None;
        Assert.Null(settings.FindToggleConflict());
    }

    [Fact]
    public void Clone_CopiesTheVoiceSettings()
    {
        var live = new AppSettings
        {
            VoiceEnabled = true,
            VoiceTrigger = KeyBinding.Combo(0x4B),
            VoiceTriggerMode = VoiceTriggerMode.Toggle,
            VoiceOutputMode = VoiceOutputMode.Live,
            VoiceSmooth = true,
        };
        var draft = live.Clone();
        draft.VoiceSmooth = false;
        draft.VoiceTriggerMode = VoiceTriggerMode.Hold;

        Assert.True(live.VoiceSmooth);
        Assert.Equal(VoiceTriggerMode.Toggle, live.VoiceTriggerMode);
        Assert.Equal(KeyBinding.Combo(0x4B), draft.VoiceTrigger);
        Assert.Equal(VoiceOutputMode.Live, draft.VoiceOutputMode);
        Assert.True(draft.VoiceEnabled);
    }

    [Fact]
    public void Clone_CopiesEverySettablePropertyAndNobodyElseSharesAList()
    {
        // 逐项手抄的 Clone 漏掉新加的设置项时，症状是「设置页改了不生效」，而且没有任何测试会红。
        // 这里把每个可写属性都填成非默认值再比一遍：以后加设置项，只要 Clone 忘了带上，这条就红。
        var live = new AppSettings
        {
            StartupMode = InputMode.Pinyin,
            ChinesePunctuation = false,
            EnglishToggleCommitsCode = false,
            EnglishToggle = KeyBinding.Combo(Backtick, ctrl: true, alt: true),
            PunctuationToggle = KeyBinding.None,
            EnabledToggle = KeyBinding.Combo(F12, shift: true),
            VoiceEnabled = true,
            VoiceTrigger = KeyBinding.Combo(0x4B),
            VoiceTriggerMode = VoiceTriggerMode.Toggle,
            VoiceOutputMode = VoiceOutputMode.Live,
            VoiceSmooth = true,
            VoiceResourceId = "volc.bigasr.sauc.duration",
            PageSize = 5,
            PageKeys = PageKeySet.LeftRight,
            CandidatePlacement = CandidatePlacement.BottomRight,
            SymbolPanelPlacement = PanelPlacement.Caret,
            TrayDoubleClickOpensSymbols = true,
            WindowRules = [new("chrome.exe", WindowMode.English)],
            PassThroughWindows = ["Wow.exe"],
            WordOrders = [new WordOrder("qqqq", ["金", "狗狗"])],
            PinyinWordOrders = [new WordOrder("gui", ["贵", "鬼"])],
        };

        var draft = live.Clone();

        var writable = typeof(AppSettings)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanWrite && property.CanRead)
            .ToList();
        Assert.NotEmpty(writable);
        foreach (var property in writable)
        {
            Assert.Equal(Describe(property.GetValue(live)), Describe(property.GetValue(draft)));
        }

        // 列表必须是独立副本：共享同一个列表的话，设置界面里删一条就当场改掉了正在生效的那份。
        foreach (var property in writable.Where(property => property.PropertyType == typeof(List<WindowRule>)
                     || property.PropertyType == typeof(List<string>)
                     || property.PropertyType == typeof(List<WordOrder>)))
        {
            Assert.NotSame(property.GetValue(live), property.GetValue(draft));
        }
    }

    [Fact]
    public void Save_LeavesNoTempFileAndAReplacedFileStaysReadable()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-settings-{Guid.NewGuid():N}.json");
        try
        {
            new AppSettings { StartupMode = InputMode.English }.Save(path);
            var second = AppSettings.Load(path);
            second.StartupMode = InputMode.Pinyin;
            second.Save(path);

            Assert.Equal(InputMode.Pinyin, AppSettings.Load(path).StartupMode);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Save_KeepsTheOldFileWhenTheReplaceFails()
    {
        // 先写临时文件再换上去的意义就在这里：换不上去时正式文件还是上一份完整配置，
        // 而不是被写成半截 JSON 之后 Load 静默退回默认值（用户看到的是「设置全丢了」）。
        var path = Path.Combine(Path.GetTempPath(), $"bobime-settings-{Guid.NewGuid():N}.json");
        try
        {
            new AppSettings { StartupMode = InputMode.English }.Save(path);

            using (new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var draft = AppSettings.Load(path);
                draft.StartupMode = InputMode.Pinyin;
                Assert.ThrowsAny<IOException>(() => draft.Save(path));
            }

            Assert.Equal(InputMode.English, AppSettings.Load(path).StartupMode);
        }
        finally
        {
            File.Delete(path);
            if (File.Exists(path + ".tmp"))
            {
                File.Delete(path + ".tmp");
            }
        }
    }

    private static string Describe(object? value) => value switch
    {
        null => "null",
        string text => text,
        System.Collections.IEnumerable items => JsonSerializer.Serialize(items, items.GetType()),
        _ => value.ToString() ?? "",
    };

    [Fact]
    public void Settings_SurviveAFileRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-settings-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new AppSettings
            {
                StartupMode = InputMode.Pinyin,
                ChinesePunctuation = false,
                EnglishToggleCommitsCode = false,
                EnglishToggle = KeyBinding.Combo(Backtick, ctrl: true),
                PunctuationToggle = KeyBinding.None,
                EnabledToggle = KeyBinding.Combo(F12, ctrl: true, alt: true),
                PageSize = 5,
                PageKeys = PageKeySet.LeftRight,
                CandidatePlacement = CandidatePlacement.BottomRight,
                SymbolPanelPlacement = PanelPlacement.Caret,
                TrayDoubleClickOpensSymbols = true,
                WindowRules = [new("chrome.exe", WindowMode.English), new("QQ.exe", WindowMode.Chinese)],
                PassThroughWindows = ["Wow.exe"],
                WordOrders = [new WordOrder("QQQQ", ["金", "狗狗"]), new WordOrder("kan", ["呓", "看"])],
                PinyinWordOrders = [new WordOrder("gui", ["贵", "鬼"])],
            };

            settings.Save(path);
            var loaded = AppSettings.Load(path);

            Assert.Equal(InputMode.Pinyin, loaded.StartupMode);
            Assert.False(loaded.ChinesePunctuation);
            Assert.False(loaded.EnglishToggleCommitsCode);
            Assert.Equal(settings.EnglishToggle, loaded.EnglishToggle);
            Assert.True(loaded.PunctuationToggle.IsNone);
            Assert.Equal(settings.EnabledToggle, loaded.EnabledToggle);
            Assert.Equal(5, loaded.PageSize);
            Assert.Equal(PageKeySet.LeftRight, loaded.PageKeys);
            Assert.Equal(CandidatePlacement.BottomRight, loaded.CandidatePlacement);
            Assert.Equal(PanelPlacement.Caret, loaded.SymbolPanelPlacement);
            Assert.True(loaded.TrayDoubleClickOpensSymbols);
            Assert.Equal(["chrome.exe:english", "QQ.exe:chinese"],
                loaded.WindowRules.Select(rule => rule.Token));
            Assert.Equal(["Wow.exe"], loaded.PassThroughWindows);
            Assert.Equal(["qqqq:金,狗狗", "kan:呓,看"], loaded.WordOrders.Select(rule => rule.Token));
            Assert.Equal(["gui:贵,鬼"], loaded.PinyinWordOrders.Select(rule => rule.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingOrBrokenFile_FallsBackToDefaults()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"bobime-none-{Guid.NewGuid():N}.json");
        Assert.Equal(new AppSettings().EnglishToggle, AppSettings.Load(missing).EnglishToggle);

        var broken = Path.Combine(Path.GetTempPath(), $"bobime-broken-{Guid.NewGuid():N}.json");
        File.WriteAllText(broken, "{ 这不是 json");
        try
        {
            Assert.Equal(new AppSettings().PageSize, AppSettings.Load(broken).PageSize);
        }
        finally
        {
            File.Delete(broken);
        }
    }

    [Fact]
    public void HandEditedValues_OutOfRangeAreClamped()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-clamp-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """{"pageSize": 40, "pageKeys": 99, "candidatePlacement": 99}""");
            var loaded = AppSettings.Load(path);

            Assert.Equal(9, loaded.PageSize);
            Assert.Equal(PageKeySet.Brackets, loaded.PageKeys);
            Assert.Equal(CandidatePlacement.Caret, loaded.CandidatePlacement);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void HandEditedRuleTokens_AreReadAndJunkDropped()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-rules-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {"windowRules": ["wow.exe:chinese", "QQ", "game.exe+pass", ":english", "notepad:french", "wow:english"]}
                """);
            var loaded = AppSettings.Load(path);

            // 档位漏写按英文档，认不出档位的丢掉，同一个程序只留先出现的那条；
            // 旧版混在规则表里的 +pass 条目迁到独立的整窗放行名单。
            Assert.Equal(["wow.exe:chinese", "QQ:english"],
                loaded.WindowRules.Select(rule => rule.Token));
            Assert.Equal(["game.exe"], loaded.PassThroughWindows);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LegacyPassThroughRules_MoveToTheirOwnList()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-pass-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {"windowRules": ["wow.exe:english+pass", "chrome.exe:english", "game.exe+pass"], "passThroughWindows": ["Chrome", "  ", "rustdesk.exe"]}
                """);
            var loaded = AppSettings.Load(path);

            Assert.Equal(["chrome.exe:english"], loaded.WindowRules.Select(rule => rule.Token));
            Assert.Equal(["Chrome", "rustdesk.exe", "wow.exe", "game.exe"], loaded.PassThroughWindows);

            loaded.Save(path);
            var saved = File.ReadAllText(path);
            var reloaded = AppSettings.Load(path);
            Assert.DoesNotContain("+pass", saved);
            Assert.Equal(["chrome.exe:english"], reloaded.WindowRules.Select(rule => rule.Token));
            Assert.Equal(["Chrome", "rustdesk.exe", "wow.exe", "game.exe"], reloaded.PassThroughWindows);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void HandEditedWordOrderTokens_AreReadAndJunkDropped()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-order-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {"wordOrders": ["qqqq:金,狗狗", "QQQQ:狗,金", "kan: 呓 , 看 ", "ab1:甲", ":乙", "aa:", "aaaa:甲,甲,乙"]}
                """);
            var loaded = AppSettings.Load(path);

            // 编码一律转小写，同一个编码只留先出现的那条，词去重；编码或词不成形的丢掉。
            Assert.Equal(["qqqq:金,狗狗", "kan:呓,看", "aaaa:甲,乙"], loaded.WordOrders.Select(rule => rule.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheTwoWordOrderKeys_StayOnTheirOwnSide()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-orders-{Guid.NewGuid():N}.json");
        try
        {
            // 同一个编码两边各记一条：写在哪个键里就归哪边，互不覆盖、也互不清洗。
            File.WriteAllText(path, """
                {"wordOrders": ["gui:工,亚"], "pinyinWordOrders": ["gui:贵,鬼", "GUI:鬼,贵"]}
                """);
            var loaded = AppSettings.Load(path);

            Assert.Equal(["gui:工,亚"], loaded.WordOrders.Select(rule => rule.Token));
            Assert.Equal(["gui:贵,鬼"], loaded.PinyinWordOrders.Select(rule => rule.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OldFile_WithoutThePinyinKey_LoadsNoPinyinOrders()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-orders-old-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {"wordOrders": ["qqqq:金,狗狗"]}
                """);
            var loaded = AppSettings.Load(path);

            // 老配置只有五笔那一套；拼音那一套缺键就是空表，等于没这个功能，不需要迁移。
            Assert.Equal(["qqqq:金,狗狗"], loaded.WordOrders.Select(rule => rule.Token));
            Assert.Empty(loaded.PinyinWordOrders);
            // 切英文上屏那条也是后加的：缺键就按默认开着，老配置不用改。
            Assert.True(loaded.EnglishToggleCommitsCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ExportedFile_ImportsBackTheSameSettings()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-export-{Guid.NewGuid():N}.json");
        var source = new AppSettings
        {
            StartupMode = InputMode.Pinyin,
            ChinesePunctuation = false,
            EnglishToggleCommitsCode = false,
            EnglishToggle = KeyBinding.Combo(0x41, ctrl: true, shift: true),
            PageSize = 5,
            PageKeys = PageKeySet.MinusEqual,
            CandidatePlacement = CandidatePlacement.Mouse,
            WindowRules =
            [
                new WindowRule("wow.exe", WindowMode.Chinese),
            ],
            PassThroughWindows = ["game"],
            WordOrders = [new WordOrder("qqqq", ["金", "狗"])],
            PinyinWordOrders = [new WordOrder("gui", ["贵", "鬼"])],
        };
        try
        {
            source.Save(path);
            Assert.True(AppSettings.TryLoadFrom(path, out var loaded));

            Assert.Equal(source.StartupMode, loaded.StartupMode);
            Assert.Equal(source.ChinesePunctuation, loaded.ChinesePunctuation);
            Assert.Equal(source.EnglishToggleCommitsCode, loaded.EnglishToggleCommitsCode);
            Assert.Equal(source.EnglishToggle, loaded.EnglishToggle);
            Assert.Equal(source.PageSize, loaded.PageSize);
            Assert.Equal(source.PageKeys, loaded.PageKeys);
            Assert.Equal(source.CandidatePlacement, loaded.CandidatePlacement);
            Assert.Equal(
                source.WindowRules.Select(rule => rule.Token),
                loaded.WindowRules.Select(rule => rule.Token));
            Assert.Equal(source.PassThroughWindows, loaded.PassThroughWindows);
            Assert.Equal(
                source.WordOrders.Select(rule => rule.Token),
                loaded.WordOrders.Select(rule => rule.Token));
            Assert.Equal(
                source.PinyinWordOrders.Select(rule => rule.Token),
                loaded.PinyinWordOrders.Select(rule => rule.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Import_HandMinifiedFileWithOnlyPassThroughList_StillCountsAsOurConfig()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-hand-pass-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {"passThroughWindows": ["rustdesk.exe"]}
                """);
            Assert.True(AppSettings.TryLoadFrom(path, out var loaded));

            Assert.Equal(["rustdesk.exe"], loaded.PassThroughWindows);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Import_HandMinifiedFile_StillCountsAsOurConfig()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-hand-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {"pageSize": 4, "windowRules": ["wow:chinese"]}
                """);
            Assert.True(AppSettings.TryLoadFrom(path, out var loaded));

            Assert.Equal(4, loaded.PageSize);
            Assert.Equal(["wow:chinese"], loaded.WindowRules.Select(rule => rule.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("""{"name": "BobIme", "version": "1.1.6"}""")]
    [InlineData("""{"startupMode": "pinyin", """)]
    [InlineData("")]
    public void Import_ForeignOrBrokenFile_IsRefused(string body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-bad-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, body);
            Assert.False(AppSettings.TryLoadFrom(path, out _));

            // 常驻进程那条路照旧兜底，坏文件不能把启动挡住。
            Assert.Equal(new AppSettings().PageSize, AppSettings.Load(path).PageSize);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Import_MissingFile_IsRefused() =>
        Assert.False(AppSettings.TryLoadFrom(
            Path.Combine(Path.GetTempPath(), $"bobime-none-{Guid.NewGuid():N}.json"), out _));

    [Fact]
    public void Import_OutOfRangeValues_AreClamped()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bobime-clamp-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {"startupMode": 3, "pageSize": 99}
                """);
            Assert.True(AppSettings.TryLoadFrom(path, out var loaded));

            Assert.Equal(9, loaded.PageSize);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Conflict_IsReportedForTheTwoNamesSharingAKey()
    {
        var conflict = Conflicting().FindToggleConflict();

        Assert.NotNull(conflict);
        Assert.Equal(("切换中英输入", "切换中英标点"), conflict!.Value);
    }

    [Fact]
    public void UnboundToggles_NeverConflict() =>
        Assert.Null(new AppSettings
        {
            EnglishToggle = KeyBinding.None,
            PunctuationToggle = KeyBinding.None,
            EnabledToggle = KeyBinding.None,
        }.FindToggleConflict());

    [Fact]
    public void DefaultPunctuationToggle_SwitchesPunctuationAndIsConsumed()
    {
        var controller = NewController();

        var decision = controller.OnKeyDown(Key(OemPeriod, ctrl: true));

        Assert.True(decision.Consume);
        Assert.False(controller.ChinesePunctuation);

        controller.OnKeyDown(Key(OemPeriod, ctrl: true));
        Assert.True(controller.ChinesePunctuation);
    }

    [Fact]
    public void PunctuationToggle_LeavesEnglishModeAlone()
    {
        var controller = NewController();
        controller.SetChineseMode(false);

        Assert.False(controller.OnKeyDown(Key(OemPeriod, ctrl: true)).Consume);
        Assert.True(controller.ChinesePunctuation);
    }

    [Fact]
    public void PunctuationToggle_KeepsTheHalfTypedCode()
    {
        var controller = NewController();
        controller.OnKeyDown(Letter('k'));

        controller.OnKeyDown(Key(OemPeriod, ctrl: true));

        // 换标点档不该把手上那半截编码弄丢。
        Assert.Equal("k", controller.Buffer);
    }

    [Fact]
    public void ComboEnglishToggle_SwitchesBothWays()
    {
        var controller = NewController(new AppSettings { EnglishToggle = KeyBinding.Combo(Backtick, ctrl: true) });

        Assert.True(controller.OnKeyDown(Key(Backtick, ctrl: true)).Consume);
        Assert.False(controller.ChineseMode);
        Assert.False(controller.OnKeyDown(Letter('k')).Consume);

        controller.OnKeyDown(Key(Backtick, ctrl: true));
        Assert.True(controller.ChineseMode);
    }

    [Fact]
    public void CustomEnabledToggle_ReplacesCtrlSpace()
    {
        var controller = NewController(new AppSettings
        {
            EnabledToggle = KeyBinding.Combo(F12, ctrl: true, alt: true),
        });

        Assert.False(controller.OnKeyDown(Key(VirtualKey.Space, ctrl: true)).Consume);
        Assert.True(controller.Enabled);

        Assert.True(controller.OnKeyDown(Key(F12, ctrl: true, alt: true)).Consume);
        Assert.False(controller.Enabled);
    }

    [Fact]
    public void PageKeys_CanMoveToMinusEqual()
    {
        var controller = NewController(new AppSettings { PageKeys = PageKeySet.MinusEqual });
        controller.OnKeyDown(Letter('k'));

        // - 是上一页、= 是下一页，和 [ ] 的分工一样。
        Assert.True(controller.OnKeyDown(Key(OemEqual)).Consume);
        Assert.Equal(2, controller.Page);
        Assert.True(controller.OnKeyDown(Key(OemMinus)).Consume);
        Assert.Equal(1, controller.Page);

        // 换到 - = 之后，方括号就还回目标程序：顺手上屏首候选再放行。
        var bracket = controller.OnKeyDown(Key(OemOpen));
        Assert.False(bracket.Consume);
        Assert.NotNull(bracket.CommitText);
    }

    [Fact]
    public void PageSize_DrivesHowManyCandidatesOnePageHolds()
    {
        var controller = NewController();
        controller.OnKeyDown(Letter('k'));

        Assert.Equal(9, controller.Candidates.Count);

        controller.PageSize = 3;

        // 改档位当场重切当前页，不用等下一次按键。
        Assert.Equal(3, controller.Candidates.Count);
        Assert.True(controller.Pages > 3);
    }

    [Fact]
    public void PageSize_GrowingKeepsThePageInsideTheList()
    {
        var controller = NewController();
        controller.OnKeyDown(Letter('k'));
        for (var i = 1; i < controller.Pages; i++)
        {
            controller.TurnPage(true);
        }

        Assert.Equal(controller.Pages, controller.Page);

        controller.PageSize = 3;

        // 页码不能停在一页不存在的位置上。
        Assert.True(controller.Page <= controller.Pages);
        Assert.Equal("k", controller.Buffer);
    }

    [Theory]
    [InlineData(Keys.A | Keys.Control, 0x41, true, false, false)]
    [InlineData(Keys.D | Keys.Alt, 0x44, false, true, false)]
    [InlineData(Keys.F12 | Keys.Control | Keys.Alt, 0x7B, true, true, false)]
    [InlineData(Keys.OemPeriod | Keys.Control | Keys.Shift, 0xBE, true, false, true)]
    [InlineData(Keys.Space | Keys.Shift, 0x20, false, false, true)]
    public void CaptureBoxKeyData_BecomesACombo(Keys keyData, uint vk, bool ctrl, bool alt, bool shift) =>
        Assert.Equal(KeyBinding.Combo(vk, ctrl, alt, shift), KeyBinding.FromKeyData(keyData));

    [Fact]
    public void Plain_alt_combo_means_alt_without_ctrl()
    {
        Assert.True(KeyBinding.Combo(0x44, alt: true).IsPlainAltCombo);
        Assert.False(KeyBinding.Combo(0x44, alt: true).IsShiftedPlainAltCombo);
        Assert.True(KeyBinding.Combo(0x44, alt: true, shift: true).IsPlainAltCombo);
        Assert.True(KeyBinding.Combo(0x44, alt: true, shift: true).IsShiftedPlainAltCombo);
        Assert.False(KeyBinding.Combo(0x41, ctrl: true, alt: true).IsPlainAltCombo);
        Assert.False(KeyBinding.Combo(0x41, ctrl: true, alt: true, shift: true).IsShiftedPlainAltCombo);
        Assert.False(KeyBinding.Combo(0x41, ctrl: true).IsPlainAltCombo);
        Assert.False(KeyBinding.TapOf(0xA4).IsPlainAltCombo);
        Assert.False(KeyBinding.TapOf(0xA0).IsShiftedPlainAltCombo);
        Assert.False(KeyBinding.None.IsPlainAltCombo);
    }

    [Theory]
    [InlineData(Keys.B)]
    [InlineData(Keys.LShiftKey)]
    [InlineData(Keys.RMenu)]
    [InlineData(Keys.Menu | Keys.Alt)]
    [InlineData(Keys.ShiftKey | Keys.Shift)]
    [InlineData(Keys.ControlKey | Keys.Control)]
    public void CaptureBoxKeyData_WithoutAUsableShapeIsRejected(Keys keyData) =>
        Assert.Null(KeyBinding.FromKeyData(keyData));

    [Theory]
    [InlineData(0xA0, true)]
    [InlineData(0xA5, true)]
    [InlineData(0x10, false)]
    [InlineData(0x20, false)]
    public void OnlyLeftRightModifierVksCanServeAsATapKey(uint vk, bool expected) =>
        Assert.Equal(expected, KeyBinding.IsModifierKey(vk));

    // lParam 按 Win32 键盘消息的老规矩排：bits 16–23 扫描码，bit 24 扩展位（右 Ctrl / 右 Alt）。
    [Theory]
    [InlineData(0x10u, 0x002A0001L, 0xA0u)] // 左 Shift：扫描码 0x2A，无扩展位
    [InlineData(0x10u, 0x00360001L, 0xA1u)] // 右 Shift：扫描码 0x36，无扩展位
    [InlineData(0x11u, 0x001D0001L, 0xA2u)] // 左 Ctrl
    [InlineData(0x11u, 0x011D0001L, 0xA3u)] // 右 Ctrl：带扩展位
    [InlineData(0x12u, 0x00380001L, 0xA4u)] // 左 Alt
    [InlineData(0x12u, 0x01380001L, 0xA5u)] // 右 Alt：带扩展位
    [InlineData(0xA5u, 0x00000001L, 0xA5u)] // 本来就是左右分开的 VK 原样返回
    [InlineData(0x41u, 0x011E0001L, 0u)]    // 普通键不是修饰键
    public void GenericModifierMessage_ResolvesToLeftOrRightVk(uint vk, long lParam, uint expected) =>
        Assert.Equal(expected, KeyBinding.ModifierVkOf(vk, (nint)lParam));

    [Theory]
    [InlineData(CandidatePlacement.Caret, "跟随输入光标")]
    [InlineData(CandidatePlacement.Mouse, "跟随鼠标")]
    [InlineData(CandidatePlacement.BottomRight, "桌面右下角")]
    public void CandidatePlacement_NamesTheThreePositions(CandidatePlacement placement, string label) =>
        Assert.Equal(label, placement.Display());

    [Theory]
    [InlineData("Wow.exe")]
    [InlineData("wow")]
    [InlineData("WOW.EXE")]
    [InlineData("  wow.exe  ")]
    [InlineData(@"C:\Games\World of Warcraft\_retail\Wow.exe")]
    public void AnySpellingOfTheProgramMatchesTheRuleName(string name) =>
        Assert.Equal(WindowMode.Chinese, WindowRule.Find([new WindowRule("Wow.exe", WindowMode.Chinese)], name)?.Mode);

    [Theory]
    [InlineData("WowClassic.exe")]
    [InlineData("notepad")]
    [InlineData("")]
    [InlineData(null)]
    public void OtherProgramsMatchNoRule(string? name) =>
        Assert.Null(WindowRule.Find([new WindowRule("Wow.exe", WindowMode.English)], name));

    [Fact]
    public void EmptyRuleTableMatchesNothing()
    {
        Assert.Null(WindowRule.Find([], "notepad.exe"));
        Assert.Null(WindowRule.Find(null, "notepad.exe"));
    }

    [Theory]
    [InlineData("wow", "wow:english")]
    [InlineData("Wow.exe:chinese", "Wow.exe:chinese")]
    [InlineData("  QQ.exe:zh  ", "QQ.exe:chinese")]
    [InlineData(@"C:\Games\Wow.exe:EN", @"C:\Games\Wow.exe:english")]
    [InlineData("wow+pass", "wow:english+pass")]
    [InlineData("Wow.exe:chinese+pass", "Wow.exe:chinese+pass")]
    [InlineData(" QQ :en+PASS ", "QQ:english+pass")]
    public void RuleToken_RoundTrips(string text, string expectedToken) =>
        Assert.Equal(expectedToken, WindowRule.Parse(text)!.Token);

    [Theory]
    [InlineData("wow.exe:chinese", false)]
    [InlineData("wow.exe:chinese+pass", true)]
    public void PassThroughFlagIsThePassSuffix(string text, bool expected) =>
        Assert.Equal(expected, WindowRule.Parse(text)!.PassThrough);

    [Theory]
    [InlineData("Wow.exe")]
    [InlineData(@"C:\Games\wow.EXE")]
    public void PassThroughFlagTravelsWithTheMatchingRule(string name) =>
        Assert.True(WindowRule.Find([new WindowRule("Wow.exe", WindowMode.English, PassThrough: true)], name)!.PassThrough);

    [Theory]
    [InlineData("rustdesk.exe")]
    [InlineData("RustDesk")]
    [InlineData(@"C:\Program Files\RustDesk\RustDesk.exe")]
    [InlineData("BkRemote.exe")]
    [InlineData("bkremote")]
    [InlineData(@"C:\Program Files\BkCad\Remote\runtime\abc123\BkRemote.exe")]
    [InlineData("ToDesk.exe")]
    [InlineData("AnyDesk.exe")]
    [InlineData("SunloginClient.exe")]
    [InlineData("TeamViewer.exe")]
    [InlineData("vncviewer.exe")]
    [InlineData("tvnviewer.exe")]
    [InlineData("Moonlight.exe")]
    [InlineData("parsecd.exe")]
    public void RemoteControlViewers_AreRecognised(string name) => Assert.True(RemoteViewer.IsViewer(name));

    [Theory]
    [InlineData("mstsc.exe")] // RDP 客户端自己转发本地输入法的组码上屏，放行反而打不了中文
    [InlineData("msrdc.exe")]
    [InlineData("notepad.exe")]
    [InlineData("rustdesk-helper.exe")]
    [InlineData("bkremote-helper.exe")]
    [InlineData("BkCad.exe")]
    [InlineData("")]
    [InlineData(null)]
    public void OtherPrograms_AreNotRemoteViewers(string? name) => Assert.False(RemoteViewer.IsViewer(name));

    [Theory]
    [InlineData(true, "explorer.exe", true)]  // 闸门还认着查看窗，就照旧走剪贴板
    [InlineData(true, null, true)]
    [InlineData(false, "BkRemote.exe", true)] // 闸门被查看窗的「最小化/不可见」自报判掉了，前台还是查看窗
    [InlineData(false, "ToDesk.exe", true)]
    [InlineData(false, "explorer.exe", false)]
    [InlineData(false, null, false)]
    public void RemoteVoicePrefersClipboardPaste(bool gateIsRemotePassThrough, string? foregroundExe, bool expected) =>
        Assert.Equal(expected, Program.PrefersClipboardForVoice(gateIsRemotePassThrough, foregroundExe));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(":english")]
    [InlineData("wow:french")]
    [InlineData("+pass")]
    [InlineData("   +pass")]
    [InlineData("wow:french+pass")]
    public void MalformedRuleTextIsNotARule(string text) => Assert.Null(WindowRule.Parse(text));

    [Fact]
    public void MalformedOrMissingRuleTextFallsBackToNoRule() => Assert.Null(WindowRule.Parse(null));

    [Theory]
    [InlineData(WindowMode.English, "英文档")]
    [InlineData(WindowMode.Chinese, "中文档")]
    public void DropdownLabelNamesTheModeAndReadsBack(WindowMode mode, string label)
    {
        Assert.Equal(label, mode.Display());
        Assert.Equal(mode, WindowModeInfo.FromDisplay(label));
    }

    [Fact]
    public void DropdownTextWeDoNotKnowIsTheEnglishMode() =>
        Assert.Equal(WindowMode.English, WindowModeInfo.FromDisplay(null));

    [Fact]
    public void Normalize_KeepsTheFirstRulePerProgramAndDropsBlanks()
    {
        var kept = WindowRule.Normalize(
        [
            new WindowRule("  ", WindowMode.English), new WindowRule("Wow.exe", WindowMode.English),
            new WindowRule("wow", WindowMode.Chinese), new WindowRule("notepad.exe", WindowMode.Chinese),
            new WindowRule("NOTEPAD", WindowMode.English), new WindowRule("chrome", WindowMode.English),
            new WindowRule("game.exe", WindowMode.English, PassThrough: true),
        ]);

        Assert.Equal(["Wow.exe:english", "notepad.exe:chinese", "chrome:english", "game.exe:english+pass"],
            kept.Select(rule => rule.Token));
    }

    [Fact]
    public void Normalize_StopsAtTheLimit() =>
        Assert.Equal(WindowRule.Max, WindowRule.Normalize(
            Enumerable.Range(1, WindowRule.Max * 3).Select(i => new WindowRule($"p{i}.exe", WindowMode.English))).Count);

    [Fact]
    public void DraftGetsItsOwnCopyOfTheRuleTable()
    {
        var live = new AppSettings
        {
            WindowRules = [new WindowRule("Wow.exe", WindowMode.English)],
            PassThroughWindows = ["rustdesk"],
        };
        var draft = live.Clone();
        draft.WindowRules.Add(new WindowRule("chrome.exe", WindowMode.English));
        draft.PassThroughWindows.Add("game");

        // 设置界面里删一条不能当场改掉正在生效的那份。
        Assert.Equal(["Wow.exe:english"], live.WindowRules.Select(rule => rule.Token));
        Assert.Equal(["rustdesk"], live.PassThroughWindows);
    }

    [Theory]
    [InlineData("rustdesk.exe", true)]
    [InlineData("RustDesk", true)]
    [InlineData(@"C:\Program Files\RustDesk\RustDesk.exe", true)]
    [InlineData("BkRemote.exe", true)]
    [InlineData("bkremote-helper.exe", false)]
    [InlineData("notepad.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void PassThroughList_MatchesByProgramName(string? name, bool expected) =>
        Assert.Equal(expected, WindowPassThrough.Matches(["rustdesk", "BkRemote.exe"], name));

    [Fact]
    public void PassThroughList_NormalizesDuplicatesBlanksAndLimit()
    {
        var kept = WindowPassThrough.Normalize(["  rustdesk.exe  ", "", "RustDesk", "game", null, "GAME.exe"]);

        Assert.Equal(["rustdesk.exe", "game"], kept);
        Assert.Equal(WindowPassThrough.Max,
            WindowPassThrough.Normalize(Enumerable.Range(1, WindowPassThrough.Max * 3).Select(i => $"p{i}.exe")).Count);
    }

    [Fact]
    public void PassThroughList_ReportsDuplicatesAndOverlapWithModeRules()
    {
        var rules = new[]
        {
            new WindowRule("wow.exe", WindowMode.English),
            new WindowRule("chrome.exe", WindowMode.English),
            new WindowRule("notepad.exe", WindowMode.Chinese),
        };
        var pass = new[] { "Wow", "rustdesk.exe", "RUSTDESK" };

        Assert.Equal(["RUSTDESK"], WindowPassThrough.Duplicates(pass));
        Assert.Equal(["wow.exe"], WindowPassThrough.Overlap(rules, pass));
    }

    [Theory]
    [InlineData(InputMode.Mixed, InputMode.English, false, true)]
    [InlineData(InputMode.Wubi, InputMode.English, false, true)]
    [InlineData(InputMode.Pinyin, InputMode.English, false, true)]
    [InlineData(InputMode.English, InputMode.Mixed, false, true)]
    [InlineData(InputMode.English, InputMode.English, false, false)]
    [InlineData(InputMode.Wubi, InputMode.Wubi, false, false)]
    [InlineData(InputMode.Mixed, InputMode.English, true, false)]
    [InlineData(InputMode.Mixed, null, false, false)]
    [InlineData(InputMode.English, null, true, false)]
    public void EnteringAListedWindow_DecidesWhetherToSwitch(
        InputMode current, InputMode? target, bool alreadyForcedOn, bool expected) =>
        // 表里两个程序来回切（WoW 英文档 ↔ 微信中文档）时，后进去那一个照样要顶档；
        // 只有同一个窗口再报一次事件才不动，好让用户在里头自己切的那一次留着。
        Assert.Equal(expected, ModeOnFocus.ShouldApply(current, target, alreadyForcedOn));

    [Theory]
    [InlineData(InputMode.Mixed, InputMode.English, InputMode.English, InputMode.Mixed)]
    [InlineData(InputMode.English, InputMode.Mixed, InputMode.Mixed, InputMode.English)]
    [InlineData(InputMode.Mixed, InputMode.English, InputMode.Wubi, null)]
    [InlineData(null, InputMode.English, InputMode.Mixed, null)]
    public void LeavingAListedWindow_HandsBackOnlyWhatWeTook(
        InputMode? held, InputMode? forced, InputMode current, InputMode? expected) =>
        // 用户在表里的窗口中手动切过档，当前档位已经不是我们顶的那一档，就不该再搅动他的选择。
        Assert.Equal(expected, ModeOnFocus.ModeToRestore(held, forced, current));

    [Fact]
    public void Duplicates_AreReportedForTheLaterRule()
    {
        var rules = new[]
        {
            new WindowRule("Wow.exe", WindowMode.English),
            new WindowRule("Notepad.exe", WindowMode.Chinese),
            new WindowRule("notepad", WindowMode.English),
        };

        // 报的是后出现的那一条，好让人对得上要删掉的哪一行。
        Assert.Equal(["notepad:english"], WindowRule.Duplicates(rules).Select(rule => rule.Token));
    }

    [Fact]
    public void DistinctPrograms_NeverCollide() =>
        Assert.Empty(WindowRule.Duplicates([
            new WindowRule("Wow.exe", WindowMode.English), new WindowRule("QQ.exe", WindowMode.Chinese),
        ]));

    [Theory]
    [InlineData("Shell_TrayWnd")]
    [InlineData("shell_traywnd")]
    [InlineData("XamlExplorerHostIslandWindow")]
    [InlineData("ForegroundStaging")]
    [InlineData("ApplicationManager_DesktopShellWindow")]
    [InlineData("WorkerW")]
    [InlineData("Progman")]
    public void ShellWindows_AreRecognisedWhateverTheCase(string className) =>
        Assert.True(ShellWindows.IsShell(className));

    [Theory]
    [InlineData("Wow")]
    [InlineData("CabinetWClass")]
    [InlineData("Notepad")]
    [InlineData("")]
    [InlineData(null)]
    public void ProgramWindows_AreNotShellWindows(string? className) =>
        Assert.False(ShellWindows.IsShell(className));

    [Fact]
    public void WindowParkedOffScreen_IsUnseen()
    {
        // BkCad.App 那种停在 -32000 的 2x2 WS_VISIBLE 辅助窗：系统会把它点成前台窗口，但它看不见。
        Assert.True(WindowInfo.Unseen(
            visible: true, iconic: false, cloaked: false,
            bounds: new Rectangle(-32000, -32000, 2, 2), screen: new Rectangle(0, 0, 5120, 1440), exStyle: 0));
    }

    [Fact]
    public void TinyHelperWindowAtOrigin_IsUnseen()
    {
        // RustDesk 的 Tao 线程事件目标：停在 (0,0) 的 16x16 可见窗，点了不出字却能让钩子把字母全吞掉。
        Assert.True(WindowInfo.Unseen(
            visible: true, iconic: false, cloaked: false,
            bounds: new Rectangle(0, 0, 16, 16), screen: new Rectangle(0, 0, 5120, 1440),
            exStyle: Native.WS_EX_NOACTIVATE));
    }

    [Fact]
    public void TinyPopupWithoutNoActivate_IsStillUnseen() =>
        Assert.True(WindowInfo.Unseen(
            visible: true, iconic: false, cloaked: false,
            bounds: new Rectangle(0, 0, 24, 24), screen: new Rectangle(0, 0, 5120, 1440), exStyle: 0));

    [Fact]
    public void NoActivateOverlayWindow_IsUnseen()
    {
        // 用户激活不了的覆盖窗（候选窗、屏幕键盘一类）顶到前台时同样不是打字对象。
        Assert.True(WindowInfo.Unseen(
            visible: true, iconic: false, cloaked: false,
            bounds: new Rectangle(0, 0, 400, 300), screen: new Rectangle(0, 0, 5120, 1440),
            exStyle: Native.WS_EX_NOACTIVATE));
    }

    [Fact]
    public void ThinInputBar_StaysTypingTarget()
    {
        // 宽是够的，只是矮：无边框单行输入条仍旧能打字，不能按尺寸当看不见。
        Assert.False(WindowInfo.Unseen(
            visible: true, iconic: false, cloaked: false,
            bounds: new Rectangle(100, 100, 240, 24), screen: new Rectangle(0, 0, 5120, 1440), exStyle: 0));
    }

    [Theory]
    [InlineData(false, false, false, -32000)]
    [InlineData(true, true, false, 100)]
    [InlineData(true, false, true, 100)]
    [InlineData(true, false, false, 100)] // 0 尺寸
    public void UnseenCoversHiddenMinimizedCloakedAndEmpty(
        bool visible, bool iconic, bool cloaked, int position)
    {
        var size = position < 0 ? new Size(2, 2) : new Size(0, 0);
        Assert.True(WindowInfo.Unseen(
            visible, iconic, cloaked, new Rectangle(position, position, size.Width, size.Height),
            new Rectangle(0, 0, 5120, 1440), 0));
    }

    [Theory]
    [InlineData(100, 100, 800, 600)]
    [InlineData(-2000, 0, 1920, 1080)] // 副屏上的窗口在虚拟屏里
    public void NormalVisibleWindow_IsNotUnseen(int x, int y, int w, int h) =>
        Assert.False(WindowInfo.Unseen(
            visible: true, iconic: false, cloaked: false,
            bounds: new Rectangle(x, y, w, h), screen: new Rectangle(-2000, 0, 7120, 1440), exStyle: 0));

    [Fact]
    public void UnseenWhy_NamesTheCriterionThatHidTheWindow()
    {
        // 「前台换成 … 看不见（原因）」排查日志靠它说清是哪条判据；2026-12-19 晚 Qoder 从任务栏点回来
        // 被误判成隐藏前台，当时日志只写「看不见」，分不出是最小化没退干净还是别的。
        var screen = new Rectangle(0, 0, 5120, 1440);
        var bounds = new Rectangle(100, 100, 800, 600);
        Assert.Equal("不可见", WindowInfo.UnseenWhy(false, false, false, bounds, screen, 0));
        Assert.Equal("最小化", WindowInfo.UnseenWhy(true, true, false, bounds, screen, 0));
        Assert.Equal("被 DWM 隐藏", WindowInfo.UnseenWhy(true, false, true, bounds, screen, 0));
        Assert.Equal("尺寸 0x0", WindowInfo.UnseenWhy(true, false, false, new Rectangle(100, 100, 0, 0), screen, 0));
        Assert.Equal("在屏幕外", WindowInfo.UnseenWhy(true, false, false, new Rectangle(-32000, -32000, 800, 600), screen, 0));
        Assert.Equal("过小 16x16", WindowInfo.UnseenWhy(true, false, false, new Rectangle(0, 0, 16, 16), screen, 0));
        Assert.Equal("NOACTIVATE", WindowInfo.UnseenWhy(true, false, false, bounds, screen, Native.WS_EX_NOACTIVATE));
        Assert.Equal("", WindowInfo.UnseenWhy(true, false, false, bounds, screen, 0));
    }

    [Fact]
    public void WindowDescription_ForLog_ListsHandleProcessClassAndFlags()
    {
        Assert.Equal(
            "hwnd=0x1234，进程=BobIme.Shell.exe，类=WindowsForms10.Window，自家=是，NOACTIVATE=是",
            WindowInfo.FormatDescription(0x1234, "BobIme.Shell.exe", "WindowsForms10.Window", ownProcess: true, noActivate: true));
        Assert.Equal(
            "hwnd=0x0，进程=?，类=?，自家=否，NOACTIVATE=否",
            WindowInfo.FormatDescription(0, null, null, ownProcess: false, noActivate: false));
    }

    private static AppSettings Conflicting() => new()
    {
        EnglishToggle = KeyBinding.Combo(0x41, ctrl: true),
        PunctuationToggle = KeyBinding.Combo(0x41, ctrl: true),
    };

    private static KeyBinding Parse(string token)
    {
        KeyBinding.TryParse(token, out var binding);
        return binding;
    }

    private static ImeController NewController(AppSettings? settings = null) =>
        new(new ImeEngine(TestDict.Table)) { Settings = settings ?? new AppSettings() };

    private static KeyEvent Letter(char letter) => Key((uint)(VirtualKey.A + char.ToUpperInvariant(letter) - 'A'));

    private static KeyEvent Key(uint vk, bool ctrl = false, bool alt = false, bool shift = false) =>
        new(vk, 0, ctrl, alt, shift, false);
}
