using System.Text.Json;
using BobIme.Shell;
using BobIme.Shell.Interop;
using BobIme.Shell.Speech;
using BobIme.Shell.Translate;

namespace BobIme.Core.Tests;

/// <summary>翻译里不联网、不碰界面的那几块：豆包翻译协议、OCR 文本整理、凭证和日志文件、设置项与快捷键分发。</summary>
public class TranslateTests
{
    private const uint A = 0x41;
    private const uint B = 0x42;
    private const uint Q = 0x51;
    private const uint S = 0x53;
    private const uint T = 0x54;
    private const uint K = 0x4B;

    // ---- 语言表 ----

    [Fact]
    public void LanguageTable_Has32DistinctLanguages()
    {
        Assert.Equal(32, TranslateProtocol.Languages.Count);
        Assert.Equal(32, TranslateProtocol.Languages.Select(l => l.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(TranslateProtocol.Languages, l => l.Code == "zh-Hant" && l.Name == "中文（繁体）");
        Assert.Contains(TranslateProtocol.Languages, l => l.Code == "zh" && l.Name == "中文（简体）");
    }

    [Fact]
    public void LanguageLookup_IsCaseInsensitiveAndDescribesItself()
    {
        Assert.True(TranslateProtocol.IsKnownLanguage("en"));
        Assert.True(TranslateProtocol.IsKnownLanguage(" ZH-HANT "));
        Assert.False(TranslateProtocol.IsKnownLanguage("auto"));
        Assert.False(TranslateProtocol.IsKnownLanguage("klingon"));
        Assert.Equal("日语", TranslateProtocol.DisplayName("JA"));
        Assert.Equal("xyz", TranslateProtocol.DisplayName("xyz"));
        Assert.Equal("", TranslateProtocol.DisplayName(null));
    }

    [Theory]
    [InlineData(null, "auto")]
    [InlineData("", "auto")]
    [InlineData("  ", "auto")]
    [InlineData("auto", "auto")]
    [InlineData(" AUTO ", "auto")]
    [InlineData("en", "en")]
    [InlineData("JA", "ja")]
    [InlineData(" zh-hant ", "zh-Hant")]
    [InlineData("klingon", "auto")]
    public void NormalizeTarget_KeepsKnownCodesAndFallsBackToAuto(string? target, string expected) =>
        Assert.Equal(expected, TranslateProtocol.NormalizeTarget(target));

    [Theory]
    [InlineData("auto", "你好，世界", "en")]
    [InlineData("auto", "Hello world", "zh")]
    [InlineData("auto", "こんにちは世界", "zh")]
    [InlineData("auto", "안녕하세요", "zh")]
    [InlineData("auto", "", "zh")]
    [InlineData("ja", "你好，世界", "ja")]
    [InlineData(" EN ", "你好", "en")]
    [InlineData("bogus", "Hello", "zh")]
    public void ResolveTarget_AutoSendsChineseToEnglishAndEverythingElseToChinese(string target, string text, string expected) =>
        Assert.Equal(expected, TranslateProtocol.ResolveTarget(target, text));

    // ---- 请求体与响应 ----

    [Fact]
    public void RequestJson_CarriesTargetAndTextListWithoutSourceLanguage()
    {
        var json = TranslateProtocol.BuildRequestJson("en", ["你好，世界", "第二句"]);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("en", root.GetProperty("target_language").GetString());
        Assert.Equal(["你好，世界", "第二句"], root.GetProperty("text_list").EnumerateArray().Select(e => e.GetString()!));
        Assert.False(root.TryGetProperty("source_language", out _));
        Assert.Contains("你好，世界", json);
    }

    [Fact]
    public void RequestJson_RefusesEmptyOrTooManyTexts()
    {
        Assert.Throws<ArgumentException>(() => TranslateProtocol.BuildRequestJson("en", []));
        Assert.Throws<ArgumentException>(() =>
            TranslateProtocol.BuildRequestJson("en", Enumerable.Repeat("x", TranslateProtocol.MaxTextCount + 1).ToArray()));

        var full = TranslateProtocol.BuildRequestJson("en", Enumerable.Repeat("x", TranslateProtocol.MaxTextCount).ToArray());
        Assert.Contains("text_list", full);
    }

    [Fact]
    public void ParseResponse_ReadsAndTrimsTheFirstTranslation()
    {
        var reply = TranslateProtocol.ParseResponse("""
            {"code": 20000000, "message": "ok", "data": {"translation_list": [{"translation": "  Hello, world  ", "detected_source_language": "zh"}]}}
            """);

        Assert.Equal("Hello, world", reply.Translation);
        Assert.Equal("zh", reply.DetectedSourceLanguage);
    }

    [Fact]
    public void ParseResponse_MissingOrBlankDetectedLanguage_IsNull()
    {
        var missing = TranslateProtocol.ParseResponse(
            """{"code": 20000000, "data": {"translation_list": [{"translation": "你好"}]}}""");
        Assert.Equal("你好", missing.Translation);
        Assert.Null(missing.DetectedSourceLanguage);

        var blank = TranslateProtocol.ParseResponse(
            """{"code": 20000000, "data": {"translation_list": [{"translation": "你好", "detected_source_language": ""}]}}""");
        Assert.Null(blank.DetectedSourceLanguage);
    }

    [Theory]
    [InlineData(45000001, "参数不对")]
    [InlineData(45000130, "太长")]
    [InlineData(55000001, "内部出错")]
    [InlineData(55000999, "内部出错")]
    [InlineData(12345, "豆包翻译失败")]
    public void ParseResponse_ServerErrorCode_BecomesTranslateException(int code, string expected)
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseResponse(
            $$"""{"code": {{code}}, "message": "detail"}"""));

        Assert.Equal(code, error.Code);
        Assert.Contains(expected, error.Message);
        Assert.Contains("（detail）", error.Message);
    }

    [Fact]
    public void ParseResponse_ResourceNotGranted_SaysServiceNotOpened()
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseResponse(
            """{"code": 55000000, "message": "[resource_id=volc.speech.mt] requested resource not granted"}"""));

        Assert.Equal(55000000, error.Code);
        Assert.Contains("没有开通机器翻译服务", error.Message);
        Assert.DoesNotContain("内部出错", error.Message);
    }

    [Fact]
    public void ParseResponse_MissingCode_IsAFailureNotASuccess()
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseResponse(
            """{"data": {"translation_list": [{"translation": "x"}]}}"""));

        Assert.Equal(0, error.Code);
        Assert.Contains("豆包翻译失败", error.Message);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("\"just a string\"")]
    [InlineData("""{"code": 20000000, "data": {"translation_list": ["oops"]}}""")]
    public void ParseResponse_UnreadableShape_IsReported(string json)
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseResponse(json));

        Assert.Equal(0, error.Code);
        Assert.Contains("看不懂", error.Message);
    }

    [Theory]
    [InlineData("""{"code": 20000000, "data": {"translation_list": []}}""")]
    [InlineData("""{"code": 20000000, "data": {"translation_list": [{"translation": "   "}]}}""")]
    public void ParseResponse_BlankOrEmptyTranslationList_IsAnEmptyResult(string json)
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseResponse(json));

        Assert.Equal(0, error.Code);
        Assert.Contains("空结果", error.Message);
    }

    // ---- 错误提示 ----

    [Fact]
    public void ErrorHint_AppendsShortDetailButDropsLongOrBlank()
    {
        Assert.Equal("豆包翻译失败", TranslateErrors.Describe(12345));
        Assert.Contains("（细节）", TranslateErrors.Describe(12345, " 细节 "));
        Assert.DoesNotContain("（", TranslateErrors.Describe(12345, new string('x', 161)));
        Assert.DoesNotContain("（", TranslateErrors.Describe(12345, "   "));
    }

    [Theory]
    [InlineData(401, "API Key")]
    [InlineData(403, "API Key")]
    [InlineData(404, "机器翻译")]
    [InlineData(429, "频繁")]
    [InlineData(500, "HTTP 500")]
    [InlineData(418, "HTTP 418")]
    public void HttpStatus_IsTranslatedToAChineseHint(int status, string expected) =>
        Assert.Contains(expected, TranslateErrors.DescribeHttpStatus(status));

    // ---- OCR 文本整理 ----

    [Fact]
    public void LooksChinese_NeedsHanAndNoKanaOrHangul()
    {
        Assert.True(OcrText.LooksChinese("你好，世界！"));
        Assert.False(OcrText.LooksChinese("こんにちは世界"));
        Assert.False(OcrText.LooksChinese("안녕하세요 世界"));
        Assert.False(OcrText.LooksChinese("Hello world"));
        Assert.False(OcrText.LooksChinese(""));
    }

    [Fact]
    public void JoinWords_DropsSpacesBetweenCjkAndKeepsThemBetweenLatinWords()
    {
        Assert.Equal("你好世界", OcrText.JoinWords(["你", "好", "世", "界"]));
        Assert.Equal("Hello world", OcrText.JoinWords(["Hello", "world"]));
        Assert.Equal("Hello world你好世界ok", OcrText.JoinWords(["Hello", "world", "你好", "世界", "ok"]));
        Assert.Equal("a b", OcrText.JoinWords(["  ", "a", " ", "b"]));
        Assert.Equal("", OcrText.JoinWords([]));
    }

    [Fact]
    public void Compose_JoinsLinesWithNewlinesAndSkipsBlankOnes()
    {
        var text = OcrText.Compose([
            ["Hello", "world"],
            ["   "],
            ["你好", "世界"],
        ]);

        Assert.Equal("Hello world\n你好世界", text);
        Assert.Equal("", OcrText.Compose([]));
    }

    [Fact]
    public void ChooseBest_PrefersTheReadingWithKana()
    {
        var best = OcrText.ChooseBest([
            new OcrReading("zh-Hans-CN", "你好世界，今天天气不错"),
            new OcrReading("ja-JP", "こんにちは世界"),
            new OcrReading("en-US", "Hello world"),
        ]);

        Assert.Equal("こんにちは世界", best);
    }

    [Fact]
    public void ChooseBest_AmongKanaReadings_TakesTheOneWithMoreKana()
    {
        var best = OcrText.ChooseBest([
            new OcrReading("ja-JP", "世界です"),
            new OcrReading("en-US", "こんにちは"),
        ]);

        Assert.Equal("こんにちは", best);
    }

    [Fact]
    public void ChooseBest_OtherwisePrefersTheReadingWithMoreCjk()
    {
        var best = OcrText.ChooseBest([
            new OcrReading("en-US", "你好世"),
            new OcrReading("zh-Hans-CN", "你好世界"),
        ]);

        Assert.Equal("你好世界", best);
    }

    [Fact]
    public void ChooseBest_PureLatinText_PrefersTheNonChineseEngineEvenIfShorter()
    {
        var best = OcrText.ChooseBest([
            new OcrReading("zh-Hans-CN", "Hello world!!! (junk from the chinese engine)"),
            new OcrReading("en-US", "Hello world"),
        ]);

        Assert.Equal("Hello world", best);
    }

    [Fact]
    public void ChooseBest_OnlyChineseEngineOrBlankReadings_FallsBackGracefully()
    {
        Assert.Equal("Hello", OcrText.ChooseBest([new OcrReading("zh-Hans-CN", "Hello")]));
        Assert.Equal("", OcrText.ChooseBest([new OcrReading("en-US", "  "), new OcrReading("zh-Hans-CN", "")]));
        Assert.Equal("", OcrText.ChooseBest([]));
    }

    [Theory]
    [InlineData(400, 300, 10000, 3.0)]
    [InlineData(500, 500, 10000, 3.0)]
    [InlineData(501, 300, 10000, 2.0)]
    [InlineData(1200, 800, 10000, 2.0)]
    [InlineData(1201, 800, 10000, 1.0)]
    [InlineData(500, 500, 1000, 2.0)]
    [InlineData(0, 300, 10000, 1.0)]
    [InlineData(300, -5, 10000, 1.0)]
    public void ScaleFor_UpscalesSmallCropsAndCapsAtTheEngineLimit(int width, int height, int max, double expected) =>
        Assert.Equal(expected, OcrText.ScaleFor(width, height, max), 3);

    // ---- 凭证文件 ----

    [Fact]
    public void TranslateCredential_RoundTripsAndTrimsAndDeletesWhenEmpty()
    {
        var path = TempFile();
        try
        {
            TranslateCredential.Save("  sk-mt-123 \n", path);
            Assert.Equal("sk-mt-123", TranslateCredential.Load(path));
            Assert.True(File.Exists(path));

            TranslateCredential.Save("   ", path);
            Assert.False(File.Exists(path));
            Assert.Equal("", TranslateCredential.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TranslateCredential_LivesInItsOwnFileNotInSettingsOrTheVoiceKey()
    {
        Assert.Equal("translate-key.txt", Path.GetFileName(TranslateCredential.FilePath));
        Assert.NotEqual(AppSettings.FilePath, TranslateCredential.FilePath);
        Assert.NotEqual(VoiceCredential.FilePath, TranslateCredential.FilePath);
    }

    // ---- 翻译日志 ----

    [Fact]
    public void TranslateLog_AppendsTimestampedLinesAndRotates()
    {
        var path = TempFile(".log");
        var old = Path.ChangeExtension(path, ".old.log");
        try
        {
            FileLog.Append(path, TranslateLog.MaxBytes, "第一行", new DateTime(2026, 12, 18, 9, 5, 3, 7));
            FileLog.Append(path, TranslateLog.MaxBytes, "第二行", new DateTime(2026, 12, 18, 9, 5, 4, 10));
            Assert.Equal(
                "2026-12-18 09:05:03.007 第一行" + Environment.NewLine + "2026-12-18 09:05:04.010 第二行" + Environment.NewLine,
                File.ReadAllText(path));

            File.WriteAllText(path, new string('x', (int)TranslateLog.MaxBytes + 1));
            FileLog.Append(path, TranslateLog.MaxBytes, "新的", new DateTime(2026, 12, 18, 9, 5, 5));

            Assert.True(File.Exists(old));
            Assert.DoesNotContain("新的", File.ReadAllText(old));
            Assert.Equal("2026-12-18 09:05:05.000 新的" + Environment.NewLine, File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
            File.Delete(old);
        }
    }

    [Fact]
    public void TranslateLog_Clip_CollapsesNewlinesAndShortensLongText()
    {
        Assert.Equal("a b", TranslateLog.Clip("a\r\nb"));
        Assert.Equal(new string('字', 80) + "…", TranslateLog.Clip(new string('字', 81)));
        Assert.Equal("abc", TranslateLog.Clip("abc", 3));
    }

    // ---- 设置项 ----

    [Fact]
    public void TranslateSettings_DefaultToOffWithCtrlAltAAndTAndAutoTarget()
    {
        var settings = new AppSettings();

        Assert.False(settings.TranslateEnabled);
        Assert.Equal(KeyBinding.Combo(A, ctrl: true, alt: true), settings.TranslateScreenshotKey);
        Assert.Equal(KeyBinding.Combo(T, ctrl: true, alt: true), settings.TranslateWindowKey);
        Assert.Equal(TranslateProtocol.AutoTarget, settings.TranslateTarget);
        Assert.Null(settings.FindToggleConflict());
    }

    [Fact]
    public void TranslateSettings_SurviveAFileRoundTripWithoutTheKey()
    {
        var path = TempFile(".json");
        try
        {
            var settings = new AppSettings
            {
                TranslateEnabled = true,
                TranslateScreenshotKey = KeyBinding.Combo(S, ctrl: true, shift: true),
                TranslateWindowKey = KeyBinding.Combo(Q, ctrl: true, alt: true),
                TranslateTarget = "ja",
            };

            settings.Save(path);
            var loaded = AppSettings.Load(path);
            var text = File.ReadAllText(path);

            Assert.True(loaded.TranslateEnabled);
            Assert.Equal(settings.TranslateScreenshotKey, loaded.TranslateScreenshotKey);
            Assert.Equal(settings.TranslateWindowKey, loaded.TranslateWindowKey);
            Assert.Equal("ja", loaded.TranslateTarget);
            Assert.DoesNotContain("apiKey", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("translateKey", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("translate-key", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TranslateSettings_HandEditedJunkTarget_FallsBackToAuto()
    {
        var path = TempFile(".json");
        try
        {
            File.WriteAllText(path, """{"translateEnabled": true, "translateTarget": "klingon", "translateScreenshotKey": "alt+z"}""");
            var loaded = AppSettings.Load(path);

            Assert.True(loaded.TranslateEnabled);
            Assert.Equal("auto", loaded.TranslateTarget);
            Assert.Equal(KeyBinding.Combo(0x5A, alt: true), loaded.TranslateScreenshotKey);
            Assert.Equal(new AppSettings().TranslateWindowKey, loaded.TranslateWindowKey);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TranslateKeys_CountAsConflictsOnlyWhenEnabled()
    {
        var settings = new AppSettings
        {
            EnglishToggle = KeyBinding.Combo(A, ctrl: true, alt: true),
        };

        Assert.Null(settings.FindToggleConflict());

        settings.TranslateEnabled = true;
        Assert.Equal(("切换中英输入", "截图翻译"), settings.FindToggleConflict());

        settings.TranslateScreenshotKey = KeyBinding.None;
        settings.TranslateWindowKey = KeyBinding.Combo(A, ctrl: true, alt: true);
        Assert.Equal(("切换中英输入", "翻译窗口"), settings.FindToggleConflict());

        settings.TranslateScreenshotKey = KeyBinding.Combo(A, ctrl: true, alt: true);
        Assert.Equal(("切换中英输入", "截图翻译"), settings.FindToggleConflict());

        settings.EnglishToggle = KeyBinding.Combo(B, ctrl: true);
        Assert.Equal(("截图翻译", "翻译窗口"), settings.FindToggleConflict());
    }

    [Fact]
    public void TranslateKey_MatchingTheVoiceTrigger_IsReportedWhenBothAreOn()
    {
        var settings = new AppSettings
        {
            VoiceEnabled = true,
            VoiceTrigger = KeyBinding.Combo(K),
            TranslateEnabled = true,
            TranslateScreenshotKey = KeyBinding.Combo(K),
        };

        Assert.Equal(("语音输入", "截图翻译"), settings.FindToggleConflict());
    }

    [Fact]
    public void Clone_CopiesTheTranslateSettings()
    {
        var live = new AppSettings
        {
            TranslateEnabled = true,
            TranslateScreenshotKey = KeyBinding.Combo(S, ctrl: true, alt: true),
            TranslateWindowKey = KeyBinding.Combo(Q, ctrl: true, alt: true),
            TranslateTarget = "de",
        };
        var draft = live.Clone();
        draft.TranslateEnabled = false;
        draft.TranslateTarget = "fr";
        draft.TranslateScreenshotKey = KeyBinding.None;

        Assert.True(live.TranslateEnabled);
        Assert.Equal(KeyBinding.Combo(S, ctrl: true, alt: true), live.TranslateScreenshotKey);
        Assert.Equal("de", live.TranslateTarget);
        Assert.False(draft.TranslateEnabled);
        Assert.Equal(KeyBinding.Combo(Q, ctrl: true, alt: true), draft.TranslateWindowKey);
        Assert.Equal("fr", draft.TranslateTarget);
    }

    [Fact]
    public void Import_TranslateOnlyFile_CountsAsOurConfig()
    {
        var path = TempFile(".json");
        try
        {
            File.WriteAllText(path, """{"translateEnabled": true}""");
            Assert.True(AppSettings.TryLoadFrom(path, out var loaded));
            Assert.True(loaded.TranslateEnabled);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---- 快捷键分发 ----

    [Fact]
    public void Hotkeys_AreIgnoredWhileTranslationIsOff()
    {
        using var hook = new LowLevelKeyboardHook { OnKeyDown = _ => false };
        var posted = new List<Action>();
        using var manager = new TranslationManager(posted.Add, hook, _ => { });
        manager.Configure(new AppSettings(), "key");

        Assert.False(manager.OnKeyDown(Key(A, ctrl: true, alt: true)));
        Assert.False(manager.OnKeyDown(Key(T, ctrl: true, alt: true)));
        Assert.Empty(posted);
    }

    [Fact]
    public void Hotkeys_SwallowTheirComboAndPostOnceUntilReleased()
    {
        using var hook = new LowLevelKeyboardHook { OnKeyDown = _ => false };
        var posted = new List<Action>();
        using var manager = new TranslationManager(posted.Add, hook, _ => { });
        manager.Configure(new AppSettings { TranslateEnabled = true }, "key");

        // 截图翻译默认 Ctrl+Alt+A：吞下、派一件活儿；按住连发不再派。
        Assert.True(manager.OnKeyDown(Key(A, ctrl: true, alt: true)));
        Assert.Single(posted);
        Assert.True(manager.OnKeyDown(Key(A, ctrl: true, alt: true)));
        Assert.Single(posted);

        // 别的组合不归翻译管。
        Assert.False(manager.OnKeyDown(Key(A, ctrl: true)));
        Assert.False(manager.OnKeyDown(Key(B, ctrl: true, alt: true)));
        Assert.Single(posted);

        // 松开截图键后，翻译窗口键（默认 Ctrl+Alt+T）照样单发。
        manager.OnKeyUp(Key(A));
        Assert.True(manager.OnKeyDown(Key(T, ctrl: true, alt: true)));
        Assert.Equal(2, posted.Count);
        Assert.True(manager.OnKeyDown(Key(T, ctrl: true, alt: true)));
        Assert.Equal(2, posted.Count);

        manager.OnKeyUp(Key(T));
        Assert.True(manager.OnKeyDown(Key(A, ctrl: true, alt: true)));
        Assert.Equal(3, posted.Count);
    }

    [Fact]
    public void Hotkeys_FollowCustomBindingsAndUnboundKeysPassThrough()
    {
        using var hook = new LowLevelKeyboardHook { OnKeyDown = _ => false };
        var posted = new List<Action>();
        using var manager = new TranslationManager(posted.Add, hook, _ => { });
        manager.Configure(new AppSettings
        {
            TranslateEnabled = true,
            TranslateScreenshotKey = KeyBinding.Combo(S, ctrl: true, shift: true),
            TranslateWindowKey = KeyBinding.None,
        }, "key");

        Assert.False(manager.OnKeyDown(Key(A, ctrl: true, alt: true)));
        Assert.False(manager.OnKeyDown(Key(T, ctrl: true, alt: true)));
        Assert.Empty(posted);

        Assert.True(manager.OnKeyDown(Key(S, ctrl: true, shift: true)));
        Assert.Single(posted);
    }

    private static KeyEvent Key(uint vk, bool ctrl = false, bool alt = false, bool shift = false) =>
        new(vk, 0, ctrl, alt, shift, false);

    private static string TempFile(string extension = ".txt") =>
        Path.Combine(Path.GetTempPath(), $"bobime-translate-{Guid.NewGuid():N}{extension}");
}
