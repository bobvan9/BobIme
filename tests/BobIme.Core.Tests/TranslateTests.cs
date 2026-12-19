using System.Collections;
using System.Drawing;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using BobIme.Shell;
using BobIme.Shell.Interop;
using BobIme.Shell.Speech;
using BobIme.Shell.Translate;

namespace BobIme.Core.Tests;

/// <summary>翻译里不联网、不碰界面的那几块：火山方舟协议、文字块解析、覆盖层排版计算、凭证和日志文件、设置项与快捷键分发。</summary>
public class TranslateTests
{
    private const uint A = 0x41;
    private const uint B = 0x42;
    private const uint D = 0x44;
    private const uint E = 0x45;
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
    public void ResolveTextTarget_AutoSendsChineseToEnglishAndEverythingElseToChinese(string target, string text, string expected) =>
        Assert.Equal(expected, TranslateProtocol.ResolveTextTarget(target, text));

    [Theory]
    [InlineData("你好，世界！", true)]
    [InlineData("按住右 Alt 说话，松开自动上屏。", true)]
    [InlineData("こんにちは世界", false)]
    [InlineData("世界です", false)]
    [InlineData("안녕하세요 世界", false)]
    [InlineData("Hello world", false)]
    [InlineData("12345", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void LooksChinese_NeedsHanAndNoKanaOrHangul(string? text, bool expected) =>
        Assert.Equal(expected, TranslateProtocol.LooksChinese(text));

    // ---- 提示词 ----

    [Fact]
    public void ScreenshotPrompt_FixesTheTargetWordingAndAsksForNormalizedBlockLines()
    {
        var english = TranslateProtocol.BuildScreenshotPrompt("en");
        Assert.Contains("识别图片中需要翻译的文字，翻译成英语。", english);
        Assert.Contains("[左,上,右,下,字高] 译文", english);
        Assert.Contains("0-1000", english);
        Assert.Contains("合并同一段落", english);
        Assert.Contains("已经是目标语言的文字不要输出", english);
        Assert.DoesNotContain("\"blocks\"", english);

        var auto = TranslateProtocol.BuildScreenshotPrompt("auto");
        Assert.Contains("如果原文主要是中文就翻译成英文，否则翻译成简体中文", auto);
        Assert.DoesNotContain("翻译成英语", auto);

        var bogus = TranslateProtocol.BuildScreenshotPrompt("klingon");
        Assert.Contains("如果原文主要是中文就翻译成英文，否则翻译成简体中文", bogus);
    }

    [Fact]
    public void TextSystemPrompt_StatesTheTargetRuleAndForbidsExtras()
    {
        var english = TranslateProtocol.BuildTextSystemPrompt("en");
        Assert.Contains("把用户发来的文字翻译成英语", english);
        Assert.Contains("只输出译文", english);
        Assert.Contains("不要解释", english);

        var auto = TranslateProtocol.BuildTextSystemPrompt("auto");
        Assert.Contains("如果原文主要是中文就翻译成英文，否则翻译成简体中文", auto);

        var bogus = TranslateProtocol.BuildTextSystemPrompt("klingon");
        Assert.Contains("如果原文主要是中文就翻译成英文，否则翻译成简体中文", bogus);
    }

    // ---- 请求体 ----

    [Fact]
    public void VisionRequest_CarriesModelThinkingOffMaxTokensImageDataAndPrompt()
    {
        var json = TranslateProtocol.BuildVisionRequestJson("提示词", "data:image/png;base64,AAAA");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal(TranslateProtocol.VisionModel, root.GetProperty("model").GetString());
        Assert.Equal("disabled", root.GetProperty("thinking").GetProperty("type").GetString());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.True(root.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        Assert.Equal(TranslateProtocol.VisionMaxTokens, root.GetProperty("max_tokens").GetInt32());
        Assert.False(root.TryGetProperty("response_format", out _));
        var message = root.GetProperty("messages")[0];
        Assert.Equal("user", message.GetProperty("role").GetString());
        var content = message.GetProperty("content");
        Assert.Equal("image_url", content[0].GetProperty("type").GetString());
        Assert.Equal("data:image/png;base64,AAAA", content[0].GetProperty("image_url").GetProperty("url").GetString());
        Assert.Equal("text", content[1].GetProperty("type").GetString());
        Assert.Equal("提示词", content[1].GetProperty("text").GetString());
        Assert.Contains("提示词", json);
    }

    [Fact]
    public void TextRequest_SendsSystemAndUserMessagesWithThinkingOff()
    {
        var json = TranslateProtocol.BuildTextRequestJson("你是翻译引擎。", "你好，世界");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal(TranslateProtocol.TextModel, root.GetProperty("model").GetString());
        Assert.Equal("disabled", root.GetProperty("thinking").GetProperty("type").GetString());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.True(root.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        Assert.False(root.TryGetProperty("response_format", out _));
        var messages = root.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("你是翻译引擎。", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("你好，世界", messages[1].GetProperty("content").GetString());
        Assert.Contains("你好，世界", json);
    }

    // ---- 回复信封 ----

    [Fact]
    public void ParseChatResponse_ReadsContentAndTokenUsage()
    {
        var reply = TranslateProtocol.ParseChatResponse("""
            {"choices":[{"message":{"role":"assistant","content":"Hello, world"},"finish_reason":"stop"}],"usage":{"prompt_tokens":70,"completion_tokens":19,"total_tokens":89}}
            """);

        Assert.Equal("Hello, world", reply.Content);
        Assert.Equal(70, reply.PromptTokens);
        Assert.Equal(19, reply.CompletionTokens);
        Assert.Equal("stop", reply.FinishReason);
    }

    [Fact]
    public void ParseChatResponse_MissingUsage_IsZero()
    {
        var reply = TranslateProtocol.ParseChatResponse("""{"choices":[{"message":{"content":"你好"}}]}""");

        Assert.Equal("你好", reply.Content);
        Assert.Equal(0, reply.PromptTokens);
        Assert.Equal(0, reply.CompletionTokens);
        Assert.Equal("", reply.FinishReason);
    }

    [Theory]
    [InlineData("""{"choices":[{"message":{"content":"   "}}]}""")]
    [InlineData("""{"choices":[{"message":{}}]}""")]
    public void ParseChatResponse_BlankOrMissingContent_IsAnEmptyResult(string json)
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseChatResponse(json));

        Assert.Equal("", error.Code);
        Assert.Contains("空结果", error.Message);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("\"just a string\"")]
    [InlineData("""{"id":"x"}""")]
    [InlineData("""{"choices":[]}""")]
    [InlineData("""{"choices":[{"message":"oops"}]}""")]
    public void ParseChatResponse_UnreadableShape_IsReported(string json)
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseChatResponse(json));

        Assert.Equal("", error.Code);
        Assert.Contains("看不懂", error.Message);
    }

    [Fact]
    public void ParseChatResponse_ErrorEnvelope_KeepsCodeAndExplains()
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseChatResponse(
            """{"error":{"code":"AuthenticationError","message":"The API key in the request is invalid."}}"""));

        Assert.Equal("AuthenticationError", error.Code);
        Assert.Contains("API Key", error.Message);
    }

    [Fact]
    public void ParseChatResponse_ModelNotOpened_SaysModelNotOpened()
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseChatResponse(
            """{"error":{"code":"InvalidEndpointOrModel.NotFound","message":"The model or endpoint doubao-seed-2-0-lite-260428 does not exist or you do not have access to it."}}"""));

        Assert.Equal("InvalidEndpointOrModel.NotFound", error.Code);
        Assert.Contains("没有开通豆包模型", error.Message);
        Assert.Contains(TranslateProtocol.VisionModel, error.Message);
    }

    [Fact]
    public void ParseChatResponse_ErrorEnvelope_RateLimitSaysTryLater()
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseChatResponse(
            """{"error":{"code":"RateLimitExceeded.EndpointRPMExceeded","message":"rpm limit"}}"""));

        Assert.Equal("RateLimitExceeded.EndpointRPMExceeded", error.Code);
        Assert.Contains("频繁", error.Message);
    }

    // ---- 流式事件 ----

    [Fact]
    public void ParseStreamDelta_ReadsContentUsageAndFinishReason()
    {
        var first = TranslateProtocol.ParseStreamDelta("""
            {"choices":[{"delta":{"role":"assistant","content":"Hello"},"finish_reason":null}]}
            """);
        Assert.Equal("Hello", first.Content);
        Assert.Equal(0, first.PromptTokens);
        Assert.Equal(0, first.CompletionTokens);
        Assert.Equal("", first.FinishReason);

        var last = TranslateProtocol.ParseStreamDelta("""
            {"choices":[{"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":70,"completion_tokens":19}}
            """);
        Assert.Equal("", last.Content);
        Assert.Equal(70, last.PromptTokens);
        Assert.Equal(19, last.CompletionTokens);
        Assert.Equal("stop", last.FinishReason);
    }

    [Fact]
    public void ParseStreamDelta_UsageOnlyEvent_IsAllowed()
    {
        var delta = TranslateProtocol.ParseStreamDelta("""
            {"choices":[],"usage":{"prompt_tokens":12,"completion_tokens":3}}
            """);

        Assert.Equal("", delta.Content);
        Assert.Equal(12, delta.PromptTokens);
        Assert.Equal(3, delta.CompletionTokens);
    }

    [Fact]
    public void ParseStreamDelta_ErrorEnvelope_KeepsCodeAndExplains()
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseStreamDelta(
            """{"error":{"code":"AuthenticationError","message":"The API key in the request is invalid."}}"""));

        Assert.Equal("AuthenticationError", error.Code);
        Assert.Contains("API Key", error.Message);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("""{"id":"x"}""")]
    [InlineData("""{"choices":[1]}""")]
    public void ParseStreamDelta_UnreadableShape_IsReported(string json)
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseStreamDelta(json));

        Assert.Equal("", error.Code);
        Assert.Contains("看不懂", error.Message);
    }

    // ---- 文字块解析 ----

    [Fact]
    public void ParseBlocks_ReadsBlockLinesWithBracketsCommasSpacesAndSize()
    {
        var blocks = TranslateProtocol.ParseBlocks("""
            [317, 20, 616, 43, 23] 从我们的课程合作伙伴 Scrimba 处学习前端、后端和 AI
            379, 27, 510, 50, 25 本文也提供简体中文版本。
            123 100 200 123 25 选择您的方案：
            - [10, 11, 120, 40] 没有字高的一项
            """);

        Assert.Equal(4, blocks.Count);
        var first = blocks[0];
        Assert.Equal(317, first.Left);
        Assert.Equal(20, first.Top);
        Assert.Equal(616, first.Right);
        Assert.Equal(43, first.Bottom);
        Assert.Equal(23f, first.FontSizePx);
        Assert.Equal("从我们的课程合作伙伴 Scrimba 处学习前端、后端和 AI", first.Translation);
        Assert.Equal("", first.Text);
        Assert.Null(first.TextColor);
        Assert.Null(first.BackgroundColor);
        Assert.False(first.Bold);
        Assert.Equal(25f, blocks[1].FontSizePx);
        Assert.Equal("本文也提供简体中文版本。", blocks[1].Translation);
        Assert.Equal(25f, blocks[2].FontSizePx);
        Assert.Equal("选择您的方案：", blocks[2].Translation);
        Assert.Equal("没有字高的一项", blocks[3].Translation);
        Assert.Equal(0f, blocks[3].FontSizePx);
    }

    [Fact]
    public void ParseBlocks_LineFormatSkipsBadLinesAndClampsCoordinates()
    {
        var blocks = TranslateProtocol.ParseBlocks("""
            以下是翻译：
            not a block
            [100, 100, 50, 200, 23] 倒框跳过
            [0, 0, 0, 0, 23] 零框跳过
            [1, 2, 3, 4, 23]
            [-50, -20, 1500, 2500, 30] 夹到整张图
            [317, 20, 616, 43, 23] 末行
            """);

        Assert.Equal(2, blocks.Count);
        Assert.Equal("夹到整张图", blocks[0].Translation);
        Assert.Equal(0, blocks[0].Left);
        Assert.Equal(0, blocks[0].Top);
        Assert.Equal(1000, blocks[0].Right);
        Assert.Equal(1000, blocks[0].Bottom);
        Assert.Equal(30f, blocks[0].FontSizePx);
        Assert.Equal("末行", blocks[1].Translation);
    }

    [Fact]
    public void ParseBlocks_LineFormatAcceptsASizeInItsOwnBrackets()
    {
        var blocks = TranslateProtocol.ParseBlocks("""
            464 11 569 39 [17] 地图与任务日志
            [691, 73, 752, 101] [20] 返回
            [691, 73, 752, 101] 返回
            """);

        Assert.Equal(3, blocks.Count);
        Assert.Equal(17f, blocks[0].FontSizePx);
        Assert.Equal("地图与任务日志", blocks[0].Translation);
        Assert.Equal(20f, blocks[1].FontSizePx);
        Assert.Equal("返回", blocks[1].Translation);
        Assert.Equal(0f, blocks[2].FontSizePx);
        Assert.Equal("返回", blocks[2].Translation);
    }

    [Fact]
    public void ParseBlocks_LineFormatKeepsALeadingNumberThatIsTooBigForFontSize()
    {
        var bracketed = TranslateProtocol.ParseBlocks("[10, 20, 500, 60] 2026 年路线图");
        var spaced = TranslateProtocol.ParseBlocks("10 20 500 60 2026 年路线图");

        Assert.Single(bracketed);
        Assert.Equal("2026 年路线图", bracketed[0].Translation);

        Assert.Single(spaced);
        Assert.Equal("2026 年路线图", spaced[0].Translation);
        Assert.Equal(0f, spaced[0].FontSizePx);
    }

    [Fact]
    public void ParseBlocks_ReadsCleanJsonBlocksWithAllFields()
    {
        var blocks = TranslateProtocol.ParseBlocks("""
            {"blocks":[
              {"box":[32,91,204,208],"text":"按住右 Alt 说话","translation":"Hold the right Alt key to talk","color":"#1F2A3B","font_size_px":81,"bold":true,"bg_color":"#fafafa"},
              {"box":[0,0,10,10],"text":"确定","translation":"OK"}
            ]}
            """);

        Assert.Equal(2, blocks.Count);
        var first = blocks[0];
        Assert.Equal(32, first.Left);
        Assert.Equal(91, first.Top);
        Assert.Equal(204, first.Right);
        Assert.Equal(208, first.Bottom);
        Assert.Equal("按住右 Alt 说话", first.Text);
        Assert.Equal("Hold the right Alt key to talk", first.Translation);
        Assert.Equal(Color.FromArgb(255, 0x1F, 0x2A, 0x3B), first.TextColor);
        Assert.Equal(81f, first.FontSizePx);
        Assert.True(first.Bold);
        Assert.Equal(Color.FromArgb(255, 0xFA, 0xFA, 0xFA), first.BackgroundColor);

        var second = blocks[1];
        Assert.Null(second.TextColor);
        Assert.Null(second.BackgroundColor);
        Assert.Equal(0f, second.FontSizePx);
        Assert.False(second.Bold);
    }

    [Fact]
    public void ParseBlocks_ToleratesFencesProseAndBareArrays()
    {
        var fenced = TranslateProtocol.ParseBlocks("""
            ```json
            {"blocks":[{"box":[1,2,300,400],"text":"a","translation":"b"}]}
            ```
            """);
        Assert.Single(fenced);

        var prose = TranslateProtocol.ParseBlocks("""好的，这是结果：{"blocks":[{"box":[1,2,300,400],"text":"a","translation":"b"}]} 希望有用。""");
        Assert.Single(prose);

        var bare = TranslateProtocol.ParseBlocks("""[{"box":[1,2,300,400],"text":"a","translation":"b"}]""");
        Assert.Single(bare);
    }

    [Fact]
    public void ParseBlocks_EmptyBlocksArray_IsAnEmptyList()
    {
        Assert.Empty(TranslateProtocol.ParseBlocks("""{"blocks":[]}"""));
        Assert.Empty(TranslateProtocol.ParseBlocks("[]"));
    }

    [Theory]
    [InlineData("no json here")]
    [InlineData("{broken")]
    [InlineData("""{"result":"none"}""")]
    [InlineData("""{"blocks":"oops"}""")]
    [InlineData("""[{"box":[1,2,300,400],"text":"a","translation":"b"}""")]
    public void ParseBlocks_UnreadableContent_IsReported(string content)
    {
        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseBlocks(content));

        Assert.Equal("", error.Code);
        Assert.Contains("看不懂", error.Message);
    }

    [Fact]
    public void ParseBlocks_SkipsBadEntriesAndClampsCoordinates()
    {
        var blocks = TranslateProtocol.ParseBlocks("""
            {"blocks":[
              {"box":[10,10,20],"text":"bad len","translation":"x"},
              {"box":[100,100,50,200],"text":"reversed","translation":"x"},
              {"box":[1,2,3,4],"text":"","translation":"x"},
              {"box":[1,2,3,4],"text":"x","translation":"   "},
              "not an object",
              {"box":[-50,-20,1500,2500],"text":"clamp","translation":"clamped","font_size_px":-3,"bold":"yes","color":"red"}
            ]}
            """);

        var block = Assert.Single(blocks);
        Assert.Equal(0, block.Left);
        Assert.Equal(0, block.Top);
        Assert.Equal(1000, block.Right);
        Assert.Equal(1000, block.Bottom);
        Assert.Equal("clamp", block.Text);
        Assert.Equal("clamped", block.Translation);
        Assert.Equal(0f, block.FontSizePx);
        Assert.False(block.Bold);
        Assert.Null(block.TextColor);
    }

    [Fact]
    public void ParseBlocks_KeepsIdentityBlocksForTheLayoutToFilter()
    {
        var blocks = TranslateProtocol.ParseBlocks("""{"blocks":[{"box":[1,2,300,400],"text":"OK","translation":"OK"}]}""");

        Assert.Single(blocks);
        Assert.True(TranslateLayout.IsNoOp(blocks[0]));
    }

    [Fact]
    public void ParseTranslation_TrimsAndRejectsBlank()
    {
        Assert.Equal("Hello", TranslateProtocol.ParseTranslation("  Hello \n"));

        var error = Assert.Throws<TranslateException>(() => TranslateProtocol.ParseTranslation(" \r\n "));
        Assert.Contains("空结果", error.Message);
    }

    [Fact]
    public void ParseColor_ReadsSixAndThreeDigitHexAndRejectsJunk()
    {
        Assert.Equal(Color.FromArgb(255, 0x1F, 0x2A, 0x3B), TranslateProtocol.ParseColor("#1F2a3B"));
        Assert.Equal(Color.FromArgb(255, 0x11, 0x22, 0x33), TranslateProtocol.ParseColor("112233"));
        Assert.Equal(Color.FromArgb(255, 0xAA, 0xBB, 0xCC), TranslateProtocol.ParseColor("#abc"));
        Assert.Null(TranslateProtocol.ParseColor(null));
        Assert.Null(TranslateProtocol.ParseColor("  "));
        Assert.Null(TranslateProtocol.ParseColor("red"));
        Assert.Null(TranslateProtocol.ParseColor("#12345"));
        Assert.Null(TranslateProtocol.ParseColor("#GGGGGG"));
    }

    // ---- 错误提示 ----

    [Fact]
    public void ErrorHint_AppendsShortDetailButDropsLongOrBlank()
    {
        Assert.Equal("豆包翻译失败", TranslateErrors.Describe("SomeCode"));
        Assert.Contains("（细节）", TranslateErrors.Describe("SomeCode", " 细节 "));
        Assert.DoesNotContain("（", TranslateErrors.Describe("SomeCode", new string('x', 161)));
        Assert.DoesNotContain("（", TranslateErrors.Describe("SomeCode", "   "));
        Assert.Equal("豆包翻译失败", TranslateErrors.Describe("", null));
    }

    [Theory]
    [InlineData("ModelNotOpen", "没有开通豆包模型")]
    [InlineData("InvalidEndpointOrModel.NotFound", "没有开通豆包模型")]
    [InlineData("AuthenticationError", "拒绝了 API Key")]
    [InlineData("AccessDenied", "拒绝了 API Key")]
    [InlineData("RateLimitExceeded", "频繁")]
    public void ErrorHint_MapsArkCodesToActionableChinese(string code, string expected) =>
        Assert.Contains(expected, TranslateErrors.Describe(code, null));

    [Fact]
    public void ErrorHint_DetailAloneCanTriggerModelNotOpenedOrBadKey()
    {
        var model = TranslateErrors.Describe("UnknownError", "The requested model does not exist or you do not have access to it.");
        Assert.Contains("没有开通豆包模型", model);
        Assert.Contains(TranslateProtocol.VisionModel, model);

        var key = TranslateErrors.Describe("", "Invalid API key");
        Assert.Contains("拒绝了 API Key", key);
    }

    [Theory]
    [InlineData(401, "API Key")]
    [InlineData(403, "API Key")]
    [InlineData(404, "找不到这个模型")]
    [InlineData(429, "频繁")]
    [InlineData(500, "HTTP 500")]
    [InlineData(503, "HTTP 503")]
    [InlineData(418, "HTTP 418")]
    public void HttpStatus_IsTranslatedToAChineseHint(int status, string expected) =>
        Assert.Contains(expected, TranslateErrors.DescribeHttpStatus(status));

    // ---- 覆盖层排版计算 ----

    private static SizeF FakeMeasure(string s, float px) => new(s.Length * px * 0.6f, px * 1.3f);

    [Fact]
    public void BlockToPixelRect_ScalesNormalizedBoxToTheImage()
    {
        var block = new TranslateBlock(100, 250, 500, 750, "a", "b", null, 0, false, null);

        var rect = block.ToPixelRect(new Size(200, 400));

        Assert.Equal(20f, rect.X, 3);
        Assert.Equal(100f, rect.Y, 3);
        Assert.Equal(80f, rect.Width, 3);
        Assert.Equal(200f, rect.Height, 3);
    }

    [Fact]
    public void OverlayFont_DefaultsToTenPointsAndConvertsConfiguredSizeByDpi()
    {
        Assert.Equal(10, TranslateLayout.DefaultOverlayFontPt);
        Assert.Equal(6, TranslateLayout.MinOverlayFontPt);
        Assert.Equal(72, TranslateLayout.MaxOverlayFontPt);

        // 按屏幕 DPI 换成 GDI+ Pixel 字体：96 DPI 下 10pt≈13.33px，120 DPI 下≈16.67px；任意设定字号同一公式。
        Assert.Equal(13.333f, TranslateLayout.OverlayFontPx(TranslateLayout.DefaultOverlayFontPt, 96f), 3);
        Assert.Equal(16.667f, TranslateLayout.OverlayFontPx(TranslateLayout.DefaultOverlayFontPt, 120f), 3);
        Assert.Equal(20f, TranslateLayout.OverlayFontPx(15, 96f), 3);
        Assert.Equal(6, TranslateLayout.ClampOverlayFontPt(1));
        Assert.Equal(72, TranslateLayout.ClampOverlayFontPt(999));
        Assert.Equal(18, TranslateLayout.ClampOverlayFontPt(18));
    }

    [Fact]
    public void SingleBlock_MergesBlocksIntoOneFullSelectionBlockInOrder()
    {
        var image = new Size(1000, 1000);
        var first = Block(20, 30, 500, 80, "第一段");
        var second = new TranslateBlock(20, 100, 500, 160, "", "Second paragraph", Color.Red, 42f, true, Color.Blue);
        var same = new TranslateBlock(20, 200, 500, 260, "原样", " 原样 ", null, 20f, false, null);
        var tiny = new TranslateBlock(0, 0, 2, 300, "原文", "tiny", null, 20f, false, null);

        var single = TranslateLayout.SingleBlock([first, second, same, tiny], image);

        Assert.NotNull(single);
        Assert.Equal(new RectangleF(0, 0, 1000, 1000), single.ToPixelRect(image));
        Assert.Equal("", single.Text);
        Assert.Equal("第一段\nSecond paragraph", single.Translation);
        Assert.Null(single.TextColor);
        Assert.Null(single.BackgroundColor);
        Assert.Equal(0f, single.FontSizePx);
        Assert.False(single.Bold);
        Assert.True(TranslateLayout.IsDrawable(single, image));
    }

    [Fact]
    public void SingleBlock_ReturnsNullWhenNothingIsDrawable()
    {
        var image = new Size(1000, 1000);
        var same = new TranslateBlock(20, 200, 500, 260, "原样", "原样", null, 20f, false, null);
        var tiny = new TranslateBlock(0, 0, 2, 300, "原文", "tiny", null, 20f, false, null);

        Assert.Null(TranslateLayout.SingleBlock([], image));
        Assert.Null(TranslateLayout.SingleBlock([same, tiny], image));
    }

    [Fact]
    public void FitOverlayFontPt_GrowsPastTheConfiguredMaximumToFillTheBlock()
    {
        // 设置值是「最小字号」：放得下就继续放大，上不封顶（超过可设范围上限 72 也照样放大）。
        Assert.Equal(40, TranslateLayout.FitOverlayFontPt(10, pt => pt > 40));
        Assert.Equal(150, TranslateLayout.FitOverlayFontPt(10, pt => pt > 150));
        Assert.Equal(72, TranslateLayout.FitOverlayFontPt(72, pt => pt > 72));
        Assert.Equal(100, TranslateLayout.FitOverlayFontPt(18, pt => pt > 100));
    }

    [Fact]
    public void FitOverlayFontPt_ClampsMinimumAndReturnsItWhenEvenThatOverflows()
    {
        Assert.Equal(TranslateLayout.MinOverlayFontPt, TranslateLayout.FitOverlayFontPt(1, _ => true));
        Assert.Equal(10, TranslateLayout.FitOverlayFontPt(10, _ => true));
        Assert.Equal(TranslateLayout.MinOverlayFontPt, TranslateLayout.FitOverlayFontPt(1, pt => pt > 3));
        Assert.Equal(11, TranslateLayout.FitOverlayFontPt(8, pt => pt > 11));
    }

    [Fact]
    public void FitOverlayFontPt_UsesActualWrappedMeasurements()
    {
        var text = string.Concat(Enumerable.Repeat("pack my box with five dozen liquor jugs and move it to the old dock now ", 3));
        TranslateLayout.WrappedText WrappedAt(int pt) =>
            TranslateLayout.WrapAtFont(text, 240, TranslateLayout.OverlayFontPx(pt, 96), 100, FakeMeasure);

        var chosen = TranslateLayout.FitOverlayFontPt(TranslateLayout.MinOverlayFontPt, pt => WrappedAt(pt).Overflows);

        Assert.True(chosen >= TranslateLayout.MinOverlayFontPt);
        Assert.False(WrappedAt(chosen).Overflows);
        Assert.True(WrappedAt(chosen + 1).Overflows);

        var shortChosen = TranslateLayout.FitOverlayFontPt(10, pt =>
            TranslateLayout.WrapAtFont("Short", 1000, TranslateLayout.OverlayFontPx(pt, 96), 1000, FakeMeasure).Overflows);
        Assert.True(shortChosen > TranslateLayout.MaxOverlayFontPt, $"expected growth past 72pt, got {shortChosen}pt");
    }

    [Fact]
    public void OverlayLayout_LongTextKeepsMinimumFontAndScrolls()
    {
        RunSta(() =>
        {
            var text = string.Concat(Enumerable.Repeat("pack my box with five dozen liquor jugs and move it to the old dock now ", 8));
            using var form = new TranslateOverlayForm(WhiteCrop(240, 100), new Rectangle(0, 0, 240, 100), [Block(0, 0, 1000, 1000, text)]);
            var drawn = DrawnBlocks(form);
            Assert.Single(drawn);
            var block = drawn[0]!;
            var font = (Font)DrawnProp(block, "Font");
            var box = (RectangleF)DrawnProp(block, "Box");
            var cover = (RectangleF)DrawnProp(block, "Cover");

            using var screen = Graphics.FromHwnd(IntPtr.Zero);
            Assert.Equal(10, IntField(form, "_overlayFontPt"));
            Assert.Equal(TranslateLayout.OverlayFontPx(10, screen.DpiY), FormField(form, "_overlayFontPx"), 3);
            Assert.Equal(TranslateLayout.DefaultOverlayFontPt, form.FittedFontPt);
            Assert.Equal("Microsoft YaHei UI", font.Name);
            Assert.Equal(TranslateLayout.OverlayFontPx(TranslateLayout.DefaultOverlayFontPt, screen.DpiY), font.Size, 3);
            Assert.Equal(new RectangleF(0, 0, 240, 100), box);
            Assert.Equal(new RectangleF(0, 0, 240, 100), cover);
            Assert.Equal(0f, (float)DrawnProp(block, "TextTop"));
            Assert.True((bool)DrawnProp(block, "Scrollable"));
            Assert.True((float)DrawnProp(block, "MaxScroll") > 0f);
        });
    }

    [Fact]
    public void OverlayLayout_StopsShrinkingAtMinimumFontAndScrollsWhenItNoLongerFits()
    {
        RunSta(() =>
        {
            var text = string.Concat(Enumerable.Repeat("pack my box with five dozen liquor jugs and move it to the old dock now ", 3));
            using var form = new TranslateOverlayForm(WhiteCrop(240, 100), new Rectangle(0, 0, 240, 100), [Block(0, 0, 1000, 1000, text)]);
            var drawn = DrawnBlocks(form)[0]!;
            var font = (Font)DrawnProp(drawn, "Font");

            using var screen = Graphics.FromHwnd(IntPtr.Zero);
            Assert.Equal(10, IntField(form, "_overlayFontPt"));
            Assert.Equal(TranslateLayout.DefaultOverlayFontPt, form.FittedFontPt);
            Assert.Equal(TranslateLayout.OverlayFontPx(form.FittedFontPt, screen.DpiY), font.Size, 3);
            Assert.True((bool)DrawnProp(drawn, "Scrollable"));
        });
    }

    [Fact]
    public void OverlayLayout_GrowsFontToFillSelectionWithoutUpperCap()
    {
        RunSta(() =>
        {
            using var screen = Graphics.FromHwnd(IntPtr.Zero);
            using (var form = new TranslateOverlayForm(WhiteCrop(240, 100), new Rectangle(0, 0, 240, 100), [Block(0, 0, 1000, 1000, "Short")]))
            {
                var drawn = DrawnBlocks(form)[0]!;
                var font = (Font)DrawnProp(drawn, "Font");
                var contentHeight = (float)DrawnProp(drawn, "ContentHeight");

                Assert.True(form.FittedFontPt > TranslateLayout.DefaultOverlayFontPt, $"expected the font to grow, got {form.FittedFontPt}pt");
                Assert.Equal(TranslateLayout.OverlayFontPx(form.FittedFontPt, screen.DpiY), font.Size, 3);
                Assert.False((bool)DrawnProp(drawn, "Scrollable"));
                Assert.True(contentHeight <= 100.5f, $"expected text to fit the 100px selection, got height {contentHeight}");
                Assert.True(contentHeight > 60f, $"expected text to fill the 100px selection, got height {contentHeight}");
            }

            using (var form = new TranslateOverlayForm(WhiteCrop(), new Rectangle(0, 0, 1000, 1000), [Block(0, 0, 1000, 1000, "Short")]))
            {
                var drawn = DrawnBlocks(form)[0]!;
                var font = (Font)DrawnProp(drawn, "Font");
                var contentHeight = (float)DrawnProp(drawn, "ContentHeight");

                Assert.True(form.FittedFontPt > TranslateLayout.MaxOverlayFontPt, $"expected the font to grow past 72pt, got {form.FittedFontPt}pt");
                Assert.Equal(TranslateLayout.OverlayFontPx(form.FittedFontPt, screen.DpiY), font.Size, 3);
                Assert.False((bool)DrawnProp(drawn, "Scrollable"));
                Assert.True(contentHeight <= 1000.5f, $"expected text to fit the 1000px selection, got height {contentHeight}");
            }
        });
    }

    [Fact]
    public void OverlayLayout_MinimumFontIsClampedAndGrowsToFillSelection()
    {
        RunSta(() =>
        {
            using var screen = Graphics.FromHwnd(IntPtr.Zero);
            using (var form = new TranslateOverlayForm(WhiteCrop(240, 100), new Rectangle(0, 0, 240, 100), [Block(0, 0, 1000, 1000, "Short")], 18))
            {
                var drawn = DrawnBlocks(form);
                Assert.Single(drawn);
                var font = (Font)DrawnProp(drawn[0]!, "Font");
                var expectedPx = TranslateLayout.OverlayFontPx(18, screen.DpiY);

                Assert.Equal(18, IntField(form, "_overlayFontPt"));
                Assert.Equal(expectedPx, FormField(form, "_overlayFontPx"), 3);
                Assert.True(form.FittedFontPt > 18, $"expected growth beyond the 18pt minimum, got {form.FittedFontPt}pt");
                Assert.Equal(TranslateLayout.OverlayFontPx(form.FittedFontPt, screen.DpiY), font.Size, 3);
                Assert.Equal("Microsoft YaHei UI", font.Name);
                Assert.False((bool)DrawnProp(drawn[0]!, "Scrollable"));
            }

            using (var huge = new TranslateOverlayForm(WhiteCrop(), new Rectangle(0, 0, 1000, 1000), [Block(0, 0, 1000, 1000, "Short")], 999))
            {
                var font = (Font)DrawnProp(DrawnBlocks(huge)[0]!, "Font");
                Assert.Equal(TranslateLayout.MaxOverlayFontPt, IntField(huge, "_overlayFontPt"));
                Assert.True(huge.FittedFontPt > TranslateLayout.MaxOverlayFontPt, $"expected growth past 72pt, got {huge.FittedFontPt}pt");
                Assert.Equal(TranslateLayout.OverlayFontPx(huge.FittedFontPt, screen.DpiY), font.Size, 3);
            }

            using (var tiny = new TranslateOverlayForm(WhiteCrop(240, 100), new Rectangle(0, 0, 240, 100), [Block(0, 0, 1000, 1000, "Short")], 1))
            {
                var font = (Font)DrawnProp(DrawnBlocks(tiny)[0]!, "Font");
                Assert.Equal(TranslateLayout.MinOverlayFontPt, IntField(tiny, "_overlayFontPt"));
                Assert.True(tiny.FittedFontPt > TranslateLayout.MinOverlayFontPt, $"expected growth beyond the 6pt minimum, got {tiny.FittedFontPt}pt");
                Assert.Equal(TranslateLayout.OverlayFontPx(tiny.FittedFontPt, screen.DpiY), font.Size, 3);
            }
        });
    }

    [Fact]
    public void OverlayLayout_ShortBoxKeepsMinimumFontWithoutScrollbar()
    {
        RunSta(() =>
        {
            using var screen = Graphics.FromHwnd(IntPtr.Zero);
            using var form = new TranslateOverlayForm(WhiteCrop(240, 10), new Rectangle(0, 0, 240, 10), [Block(0, 0, 1000, 1000, "Short line")]);
            var drawn = DrawnBlocks(form)[0]!;
            var font = (Font)DrawnProp(drawn, "Font");

            Assert.Equal(TranslateLayout.DefaultOverlayFontPt, form.FittedFontPt);
            Assert.Equal(TranslateLayout.OverlayFontPx(TranslateLayout.DefaultOverlayFontPt, screen.DpiY), font.Size, 3);
            Assert.False((bool)DrawnProp(drawn, "Scrollable"));
        });
    }

    [Fact]
    public void OverlayLayout_GrowsShortBoxToOneLineBeforeWideningRight()
    {
        RunSta(() =>
        {
            var text = "Short box that can still fit on one line by widening to the right";
            using var form = new TranslateOverlayForm(WhiteCrop(), new Rectangle(0, 0, 1000, 1000), [Block(100, 100, 150, 112, text)]);
            var drawn = DrawnBlocks(form)[0]!;
            var box = (RectangleF)DrawnProp(drawn, "Box");
            var font = (Font)DrawnProp(drawn, "Font");

            // 默认 10pt 下 12px 高的窄框装不下一行：先撑到一行高再向右扩成单行。
            Assert.Equal(FormField(form, "_overlayFontPx"), font.Size, 3);
            Assert.True(box.Width > 150f, $"expected a widened box, got width {box.Width}");
            Assert.True(box.Height >= font.GetHeight(), $"expected the box to grow to one line, got height {box.Height}");
            Assert.False((bool)DrawnProp(drawn, "Scrollable"));
        });
    }

    [Fact]
    public void Overlay_OneBlockSamplesBackgroundOnceAndPreservesScrollWhileRelayout()
    {
        RunSta(() =>
        {
            var parchment = Color.FromArgb(255, 200, 180, 140);
            var patch = Color.FromArgb(255, 30, 90, 200);
            var crop = WhiteCrop(300, 200);
            using (var g = Graphics.FromImage(crop))
            {
                g.Clear(parchment);
                using var brush = new SolidBrush(patch);
                g.FillRectangle(brush, 180, 20, 100, 60);
            }

            var modelBlocks = new[]
            {
                Block(600, 100, 950, 400, "Right paragraph"),
                Block(20, 100, 500, 300, "Left paragraph"),
            };
            var single = TranslateLayout.SingleBlock(modelBlocks, crop.Size);
            Assert.NotNull(single);
            using var form = new TranslateOverlayForm(crop, new Rectangle(0, 0, 300, 200), [single]);
            var drawn = DrawnBlocks(form);
            Assert.Single(drawn);
            var first = drawn[0]!;
            Assert.Equal("Right paragraph\nLeft paragraph", ((TranslateBlock)DrawnProp(first, "Block")).Translation);
            Assert.Equal(new RectangleF(0, 0, 300, 200), (RectangleF)DrawnProp(first, "Box"));
            Assert.Equal(parchment.ToArgb(), ((Color)DrawnProp(first, "Background")).ToArgb());
            Assert.Equal(TranslateLayout.ContrastColor(parchment).ToArgb(), ((Color)DrawnProp(first, "Foreground")).ToArgb());

            // 同一区块重排：即使裁图已被改动也沿用首次整块采样结果，滚动位置也不丢。
            using (var g = Graphics.FromImage(crop))
            {
                g.Clear(patch);
            }

            var longer = single with { Translation = single.Translation + "\n" + string.Concat(Enumerable.Repeat("more words to scroll ", 100)) };
            form.UpdateDrawable([longer]);
            Assert.Single(drawn);
            var second = drawn[0]!;
            Assert.NotSame(first, second);
            Assert.Equal(TranslateLayout.DefaultOverlayFontPt, form.FittedFontPt);
            Assert.True((bool)DrawnProp(second, "Scrollable"));
            Assert.True((float)DrawnProp(second, "MaxScroll") > 20f);
            Assert.Equal(parchment.ToArgb(), ((Color)DrawnProp(second, "Background")).ToArgb());
            DrawnSet(second, "ScrollOffset", 10f);

            var longerAgain = longer with { Translation = longer.Translation + "\nlast line" };
            form.UpdateDrawable([longerAgain]);
            Assert.Single(drawn);
            var third = drawn[0]!;
            Assert.Equal(parchment.ToArgb(), ((Color)DrawnProp(third, "Background")).ToArgb());
            Assert.Equal(10f, (float)DrawnProp(third, "ScrollOffset"), 2);
            using var screen = Graphics.FromHwnd(IntPtr.Zero);
            Assert.Equal(
                TranslateLayout.OverlayFontPx(form.FittedFontPt, screen.DpiY),
                ((Font)DrawnProp(third, "Font")).Size,
                3);
        });
    }

    [Fact]
    public void Overlay_WaitsOnClearedSampledBackgroundWithSpinnerThenRevealsTranslation()
    {
        RunSta(() =>
        {
            var parchment = Color.FromArgb(255, 200, 180, 140);
            var ink = Color.FromArgb(255, 20, 20, 20);
            var crop = WhiteCrop(240, 100);
            using (var g = Graphics.FromImage(crop))
            {
                g.Clear(parchment);
                using var brush = new SolidBrush(ink);
                g.FillRectangle(brush, 0, 0, 80, 100);
            }

            using var form = new TranslateOverlayForm(
                crop,
                new Rectangle(0, 0, 240, 100),
                [],
                10,
                waiting: true,
                ownsCrop: true);
            Assert.True((bool)FormFieldObject(form, "_waiting")!);
            Assert.Empty(DrawnBlocks(form));
            Assert.Equal(parchment.ToArgb(), ((Color)FormFieldObject(form, "_waitingBackground")!).ToArgb());
            Assert.Equal(TranslateLayout.ContrastColor(parchment).ToArgb(), ((Color)FormFieldObject(form, "_waitingForeground")!).ToArgb());

            using var waiting = new Bitmap(240, 100);
            form.DrawToBitmap(waiting, new Rectangle(0, 0, 240, 100));

            // 原图左侧的深色内容被整块清成采样背景色。
            Assert.Equal(parchment.ToArgb(), waiting.GetPixel(5, 5).ToArgb());
            Assert.Equal(parchment.ToArgb(), waiting.GetPixel(120, 5).ToArgb());
            var spinnerPixels = 0;
            for (var y = 20; y < 80; y++)
            {
                for (var x = 80; x < 160; x++)
                {
                    if (waiting.GetPixel(x, y).ToArgb() != parchment.ToArgb())
                    {
                        spinnerPixels++;
                    }
                }
            }

            Assert.True(spinnerPixels > 20, $"expected a spinner in the middle, got {spinnerPixels} pixels");

            using var frame1 = new Bitmap(240, 100);
            form.DrawToBitmap(frame1, new Rectangle(0, 0, 240, 100));
            Thread.Sleep(120);
            using var frame2 = new Bitmap(240, 100);
            form.DrawToBitmap(frame2, new Rectangle(0, 0, 240, 100));
            var spun = false;
            for (var y = 20; y < 80 && !spun; y++)
            {
                for (var x = 80; x < 160; x++)
                {
                    if (frame1.GetPixel(x, y).ToArgb() != frame2.GetPixel(x, y).ToArgb())
                    {
                        spun = true;
                        break;
                    }
                }
            }

            Assert.True(spun, "expected the waiting spinner to rotate between frames");

            // 译文回来后在同一个结果层上切换：等待态退出、背景沿用首次采样、计时器停掉。
            form.UpdateDrawable([Block(0, 0, 1000, 1000, "Translated")]);
            Assert.False((bool)FormFieldObject(form, "_waiting")!);
            var drawn = DrawnBlocks(form);
            Assert.Single(drawn);
            Assert.Equal(parchment.ToArgb(), ((Color)DrawnProp(drawn[0]!, "Background")).ToArgb());
            Assert.Equal("Translated", ((TranslateBlock)DrawnProp(drawn[0]!, "Block")).Translation);
            Assert.False(((System.Windows.Forms.Timer)FormFieldObject(form, "_spinnerTimer")!).Enabled);
        });
    }

    [Fact]
    public void Overlay_WaitingKeepsCropAliveUntilOwnershipIsTransferred()
    {
        RunSta(() =>
        {
            var crop = WhiteCrop(40, 40);
            using (new TranslateOverlayForm(crop, new Rectangle(0, 0, 40, 40), [], 10, waiting: true, ownsCrop: false))
            {
            }

            Assert.Equal(40, crop.Width);
            using (var g = Graphics.FromImage(crop))
            {
                g.Clear(Color.White);
            }

            crop.Dispose();
        });
    }

    [Fact]
    public void Overlay_ResultDrawsCopyAndCloseIconsTopRightAndNoHintPill()
    {
        RunSta(() =>
        {
            var parchment = Color.FromArgb(255, 200, 180, 140);
            var crop = WhiteCrop(320, 160);
            using (var g = Graphics.FromImage(crop))
            {
                g.Clear(parchment);
            }

            using var form = new TranslateOverlayForm(crop, new Rectangle(0, 0, 320, 160), [Block(0, 0, 1000, 1000, "Translated")]);
            using var frame = new Bitmap(320, 160);
            form.DrawToBitmap(frame, new Rectangle(0, 0, 320, 160));

            var copy = (RectangleF)FormFieldObject(form, "_copyButton")!;
            var close = (RectangleF)FormFieldObject(form, "_closeButton")!;
            Assert.True(copy.Width > 10f, $"expected a visible copy icon button, got {copy}");
            Assert.Equal(copy.Width, close.Width, 2);
            Assert.Equal(copy.Y, close.Y, 2);
            Assert.True(close.X > copy.Right);
            Assert.True(close.Right <= 320f - 4f, $"close icon should sit at the top-right, got {close}");
            Assert.True(close.Bottom < 160f / 2f, $"icons should sit at the top, got {close}");

            var iconPixels = 0;
            for (var y = 0; y < 60; y++)
            {
                for (var x = 220; x < 320; x++)
                {
                    if (frame.GetPixel(x, y).ToArgb() != parchment.ToArgb())
                    {
                        iconPixels++;
                    }
                }
            }

            Assert.True(iconPixels > 100, $"expected copy/close icons drawn at top-right, got {iconPixels} pixels");

            // 原来的底部提示条（点击复制译文 Esc / 右键关闭）和「复制全部」都不再画了：
            // 译文现在会放大到填满整个选区，不能再靠「底部条带无像素」判断，改查画药丸/提示文案的成员已经移除。
            const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Assert.Null(typeof(TranslateOverlayForm).GetMethod("DrawPills", any));
            Assert.Null(typeof(TranslateOverlayForm).GetMethod("LayoutPills", any));
            Assert.Null(typeof(TranslateOverlayForm).GetField("CopyAllText", any));
            Assert.Null(typeof(TranslateOverlayForm).GetField("HintText", any));
        });
    }

    [Fact]
    public void Overlay_ShowErrorDisplaysMessageInsideBlockInsteadOfNotice()
    {
        RunSta(() =>
        {
            var parchment = Color.FromArgb(255, 200, 180, 140);
            var crop = WhiteCrop(360, 160);
            using (var g = Graphics.FromImage(crop))
            {
                g.Clear(parchment);
            }

            using var form = new TranslateOverlayForm(crop, new Rectangle(0, 0, 360, 160), [], 10, waiting: true, ownsCrop: true);
            form.ShowError("豆包请求太频繁或额度用完了，请稍后再试");

            Assert.False((bool)FormFieldObject(form, "_waiting")!);
            Assert.Equal("豆包请求太频繁或额度用完了，请稍后再试", FormFieldObject(form, "_errorText"));
            Assert.False(((System.Windows.Forms.Timer)FormFieldObject(form, "_spinnerTimer")!).Enabled);
            Assert.Equal(TranslateUi.ErrorColor.ToArgb(), ((Color)FormFieldObject(form, "_errorForeground")!).ToArgb());
            Assert.Empty(DrawnBlocks(form));

            using var frame = new Bitmap(360, 160);
            form.DrawToBitmap(frame, new Rectangle(0, 0, 360, 160));
            Assert.Equal(parchment.ToArgb(), frame.GetPixel(4, 4).ToArgb());
            var errorPixels = 0;
            for (var y = 0; y < 160; y++)
            {
                for (var x = 0; x < 360; x++)
                {
                    var c = frame.GetPixel(x, y);
                    if (c.R > 120 && c.R > c.G + 40 && c.R > c.B + 40)
                    {
                        errorPixels++;
                    }
                }
            }

            Assert.True(errorPixels > 60, $"expected red error text drawn inside the block, got {errorPixels} pixels");
            var close = (RectangleF)FormFieldObject(form, "_closeButton")!;
            Assert.True(close.Width > 10f, "error state should keep the close icon");
        });
    }

    [Fact]
    public void Overlay_WaitingStatusShowsOnlyStableStagesAndThrottlesCountUpdates()
    {
        RunSta(() =>
        {
            var parchment = Color.FromArgb(255, 200, 180, 140);
            var crop = WhiteCrop(360, 200);
            using (var g = Graphics.FromImage(crop))
            {
                g.Clear(parchment);
            }

            using var form = new TranslateOverlayForm(crop, new Rectangle(0, 0, 360, 200), [], 10, waiting: true, ownsCrop: true);
            form.SetWaitingProgress(new TranslateWaitProgress(TranslateWaitPhase.WaitingResponse, 0));
            using (var early = new Bitmap(360, 200))
            {
                form.DrawToBitmap(early, new Rectangle(0, 0, 360, 200));
                Assert.Equal(0, CountNonBackground(early, parchment, 20, 128, 340, 155));
            }

            Assert.Null(FormFieldObject(form, "_waitingStatusText"));

            // 状态持续够久才在等待环下方画出来。
            Thread.Sleep(TranslateOverlayForm.WaitingStatusDelayMs + 60);
            using (var shown = new Bitmap(360, 200))
            {
                form.DrawToBitmap(shown, new Rectangle(0, 0, 360, 200));
                Assert.True(CountNonBackground(shown, parchment, 20, 128, 340, 155) > 60);
            }

            Assert.Equal("已发送，等待豆包响应…", FormFieldObject(form, "_waitingStatusText"));

            // 响应阶段刚露头还不换字，持续够了才换成接收中。
            form.SetWaitingProgress(new TranslateWaitProgress(TranslateWaitPhase.Receiving, 12));
            Assert.Equal("已发送，等待豆包响应…", FormFieldObject(form, "_waitingStatusText"));
            Thread.Sleep(TranslateOverlayForm.WaitingStatusDelayMs + 60);
            using (var receiving = new Bitmap(360, 200))
            {
                form.DrawToBitmap(receiving, new Rectangle(0, 0, 360, 200));
            }

            Assert.Equal("豆包已响应，正在接收译文（已收到 12 字）…", FormFieldObject(form, "_waitingStatusText"));

            // 字数不是每来一包就刷，隔一会儿才更新一次。
            form.SetWaitingProgress(new TranslateWaitProgress(TranslateWaitPhase.Receiving, 30));
            using (var throttled = new Bitmap(360, 200))
            {
                form.DrawToBitmap(throttled, new Rectangle(0, 0, 360, 200));
            }

            Assert.Equal("豆包已响应，正在接收译文（已收到 12 字）…", FormFieldObject(form, "_waitingStatusText"));
            Thread.Sleep(TranslateOverlayForm.WaitingCountUpdateMs + 60);
            using (var updated = new Bitmap(360, 200))
            {
                form.DrawToBitmap(updated, new Rectangle(0, 0, 360, 200));
            }

            Assert.Equal("豆包已响应，正在接收译文（已收到 30 字）…", FormFieldObject(form, "_waitingStatusText"));
        });
    }

    [Fact]
    public void Overlay_WaitingStatusSkipsStageReplacedBeforeItCanSettle()
    {
        RunSta(() =>
        {
            var crop = WhiteCrop(320, 160);
            using var form = new TranslateOverlayForm(crop, new Rectangle(0, 0, 320, 160), [], 10, waiting: true, ownsCrop: true);
            form.SetWaitingProgress(new TranslateWaitProgress(TranslateWaitPhase.WaitingResponse, 0));
            form.SetWaitingProgress(new TranslateWaitProgress(TranslateWaitPhase.Receiving, 8));
            Thread.Sleep(80);
            using (var frame = new Bitmap(320, 160))
            {
                form.DrawToBitmap(frame, new Rectangle(0, 0, 320, 160));
            }

            Assert.Null(FormFieldObject(form, "_waitingStatusText"));
            form.UpdateDrawable([Block(0, 0, 1000, 1000, "Translated")]);
            Assert.Null(FormFieldObject(form, "_waitingStatusText"));
        });
    }

    private static int CountNonBackground(Bitmap frame, Color background, int left, int top, int right, int bottom)
    {
        var count = 0;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                if (frame.GetPixel(x, y).ToArgb() != background.ToArgb())
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static float FormField(TranslateOverlayForm form, string name) =>
        (float)typeof(TranslateOverlayForm)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(form)!;

    private static object? FormFieldObject(TranslateOverlayForm form, string name) =>
        typeof(TranslateOverlayForm)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(form);

    private static int IntField(TranslateOverlayForm form, string name) =>
        (int)typeof(TranslateOverlayForm)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(form)!;

    [Fact]
    public void OverlayUpdate_AppendsOnlyNewBlocksAndKeepsExistingDrawnInstances()
    {
        RunSta(() =>
        {
            var first = Block(20, 20, 260, 60, "First block");
            var second = Block(20, 100, 260, 140, "Second block");
            using var form = new TranslateOverlayForm(WhiteCrop(), new Rectangle(0, 0, 1000, 1000), [first]);
            var drawn = DrawnBlocks(form);
            Assert.Single(drawn);
            var firstDrawn = drawn[0]!;

            // 最终整份结果重新解析出的等值块也要命中前缀缓存，旧块对象不重建。
            form.UpdateDrawable([first with { }, second]);
            Assert.Equal(2, drawn.Count);
            Assert.Same(firstDrawn, drawn[0]);
            Assert.Same(second, DrawnProp(drawn[1]!, "Block"));

            form.UpdateDrawable([first with { }, second with { }]);
            Assert.Equal(2, drawn.Count);
            Assert.Same(firstDrawn, drawn[0]);
        });
    }

    [Fact]
    public void OverlayUpdate_CachesSampledBackgroundPerBlock()
    {
        RunSta(() =>
        {
            var crop = WhiteCrop();
            var first = Block(20, 20, 260, 60, "First block");
            var second = Block(20, 100, 260, 140, "Second block");
            using var form = new TranslateOverlayForm(crop, new Rectangle(0, 0, 1000, 1000), [first]);
            var drawn = DrawnBlocks(form);
            Assert.Equal(Color.White.ToArgb(), ((Color)DrawnProp(drawn[0]!, "Background")).ToArgb());

            var blue = Color.FromArgb(255, 30, 90, 200);
            using (var g = Graphics.FromImage(crop))
            {
                g.Clear(blue);
            }

            form.UpdateDrawable([first, second]);
            Assert.Equal(2, drawn.Count);
            Assert.Equal(Color.White.ToArgb(), ((Color)DrawnProp(drawn[0]!, "Background")).ToArgb());
            Assert.Equal(blue.ToArgb(), ((Color)DrawnProp(drawn[1]!, "Background")).ToArgb());
        });
    }

    [Fact]
    public void OverlayUpdate_RelayoutsExistingWidenedBlockWhenNewBlockBlocksItsExtension()
    {
        RunSta(() =>
        {
            var text = "This translation is deliberately long enough to widen well past the nearby block that arrives later";
            var wide = Block(100, 100, 150, 118, text);
            using var form = new TranslateOverlayForm(WhiteCrop(), new Rectangle(0, 0, 1000, 1000), [wide]);
            var drawn = DrawnBlocks(form);
            var oldDrawn = drawn[0]!;
            var oldBox = (RectangleF)DrawnProp(oldDrawn, "Box");
            Assert.True(oldBox.Width > 150f, $"expected a widened box, got width {oldBox.Width}");

            var blocker = Block(180, 100, 280, 118, "Nearby");
            form.UpdateDrawable([wide, blocker]);
            Assert.Equal(2, drawn.Count);
            Assert.NotSame(oldDrawn, drawn[0]);
            var newBox = (RectangleF)DrawnProp(drawn[0]!, "Box");
            Assert.True(newBox.Right <= 180f - TranslateLayout.CoverInflate + 0.01f, $"box right {newBox.Right}");
            Assert.True(newBox.Width < oldBox.Width);
        });
    }

    [Fact]
    public void OverlayUpdate_FullRebuildPreservesScrollOffsetByBlockValue()
    {
        RunSta(() =>
        {
            var scrolling = Block(760, 100, 810, 150, string.Concat(Enumerable.Repeat("scroll ", 30)));
            var other = Block(20, 20, 260, 60, "Other block");
            using var form = new TranslateOverlayForm(WhiteCrop(), new Rectangle(0, 0, 1000, 1000), [scrolling, other]);
            var drawn = DrawnBlocks(form);
            var scrolled = drawn[0]!;
            Assert.True((bool)DrawnProp(scrolled, "Scrollable"));
            Assert.True((float)DrawnProp(scrolled, "MaxScroll") > 20f);
            DrawnSet(scrolled, "ScrollOffset", 10f);

            form.UpdateDrawable([scrolling with { }]);
            Assert.Single(drawn);
            var rebuilt = drawn[0]!;
            Assert.NotSame(scrolled, rebuilt);
            Assert.Equal(10f, (float)DrawnProp(rebuilt, "ScrollOffset"), 2);
        });
    }

    [Fact]
    public void Drawable_DropsADuplicateSubLineThatOverlapsItsParagraph()
    {
        var image = new Size(1000, 1000);
        var full = new TranslateBlock(10, 100, 700, 160, "", "0/1 在魔导师平台图书馆与罗马斯和昂布里克会面", null, 40, false, null);
        var duplicate = new TranslateBlock(10, 150, 500, 180, "", "在魔导师平台图书馆与罗马斯和昂布里克会面", null, 40, false, null);
        var separate = new TranslateBlock(10, 300, 500, 340, "", "在魔导师平台图书馆与罗马斯和昂布里克会面", null, 40, false, null);

        var drawable = TranslateLayout.Drawable([full, duplicate, separate], image);

        Assert.Equal(2, drawable.Count);
        Assert.Same(full, drawable[0]);
        Assert.Same(separate, drawable[1]);
    }

    [Fact]
    public void IsDrawable_FiltersIdentityAndTinyBoxesButIgnoresOriginalFontSize()
    {
        var image = new Size(1000, 1000);
        var normal = new TranslateBlock(10, 10, 300, 150, "你好", "Hello", null, 60, false, null);
        var same = new TranslateBlock(10, 10, 300, 150, " OK ", "ok", null, 60, false, null);
        var tinyBox = new TranslateBlock(0, 0, 3, 300, "你好", "Hello", null, 60, false, null);
        var tinyFont = new TranslateBlock(10, 300, 300, 450, "你好", "Hello", null, 8, false, null);

        Assert.True(TranslateLayout.IsDrawable(normal, image));
        Assert.False(TranslateLayout.IsDrawable(same, image));
        Assert.False(TranslateLayout.IsDrawable(tinyBox, image));
        Assert.True(TranslateLayout.IsDrawable(tinyFont, image));

        var drawable = TranslateLayout.Drawable([normal, same, tinyBox, tinyFont], image);
        Assert.Equal(2, drawable.Count);
        Assert.Same(normal, drawable[0]);
        Assert.Same(tinyFont, drawable[1]);
    }

    [Fact]
    public void UndrawableReason_ListsEveryFilterThatRejectedTheBlock()
    {
        var image = new Size(1000, 1000);
        var normal = new TranslateBlock(10, 10, 300, 150, "你好", "Hello", null, 60, false, null);
        var same = new TranslateBlock(10, 10, 300, 150, " OK ", "ok", null, 60, false, null);
        var tinyBox = new TranslateBlock(0, 0, 3, 300, "你好", "Hello", null, 60, false, null);
        var tinyFont = new TranslateBlock(10, 10, 300, 150, "你好", "Hello", null, 8, false, null);
        var both = new TranslateBlock(0, 0, 3, 300, "你好", "你好", null, 60, false, null);

        Assert.Equal("", TranslateLayout.UndrawableReason(normal, image));
        Assert.Equal("译文同原文", TranslateLayout.UndrawableReason(same, image));
        Assert.Equal("框 3×300px", TranslateLayout.UndrawableReason(tinyBox, image));
        Assert.Equal("", TranslateLayout.UndrawableReason(tinyFont, image));
        Assert.Equal("译文同原文+框 3×300px", TranslateLayout.UndrawableReason(both, image));
    }

    [Fact]
    public void DescribeUndrawable_NumbersEachBlockWithItsReason()
    {
        var image = new Size(1000, 1000);
        var same = new TranslateBlock(10, 10, 300, 150, " OK ", "ok", null, 60, false, null);
        var tinyBox = new TranslateBlock(0, 0, 3, 300, "你好", "Hello", null, 60, false, null);

        Assert.Equal(
            "块1：译文同原文；块2：框 3×300px",
            TranslateLayout.DescribeUndrawable([same, tinyBox], image));
    }

    [Fact]
    public void SampleBackground_ReadsTheDominantColorInsideTheBox()
    {
        using var bitmap = new Bitmap(40, 40);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.FromArgb(255, 240, 240, 240));
            using var ink = new SolidBrush(Color.FromArgb(255, 0, 0, 0));
            g.FillRectangle(ink, 14, 16, 12, 2);
            g.FillRectangle(ink, 14, 22, 12, 2);
        }

        // 框内是浅底加几条深色笔画：背景占多数，取到浅底。
        var background = TranslateLayout.SampleBackground(bitmap, new Rectangle(10, 10, 20, 20));
        Assert.Equal(Color.FromArgb(255, 240, 240, 240), background);

        // 框和图片没有交集：返回 null 让调用方退到模型报的 bg_color。
        using var sliver = new Bitmap(2, 2);
        Assert.Null(TranslateLayout.SampleBackground(sliver, new Rectangle(5, 5, 4, 4)));
    }

    [Fact]
    public void SampleBackground_PrefersTheMainClusterOverPerChannelMedians()
    {
        using var bitmap = new Bitmap(20, 20);
        Color[] fringes =
        [
            Color.FromArgb(255, 239, 239, 239),
            Color.FromArgb(255, 223, 223, 223),
            Color.FromArgb(255, 207, 207, 207),
            Color.FromArgb(255, 191, 191, 191),
            Color.FromArgb(255, 239, 223, 207),
            Color.FromArgb(255, 223, 207, 191),
            Color.FromArgb(255, 207, 191, 239),
            Color.FromArgb(255, 191, 239, 223),
        ];
        for (var i = 0; i < 20 * 20; i++)
        {
            var x = i % 20;
            var y = i / 20;
            // 40% 纯白 + 60% 多种分散的浅色彩边：三通道中位数都会被拉低，但纯白仍是最大的一簇。
            bitmap.SetPixel(x, y, i < 160 ? Color.White : fringes[(i - 160) % fringes.Length]);
        }

        var background = TranslateLayout.SampleBackground(bitmap, new Rectangle(0, 0, 20, 20));

        Assert.Equal(Color.White.ToArgb(), background?.ToArgb());
    }

    [Theory]
    [InlineData(255, 255, 255, 0, 0, 0)]
    [InlineData(0, 0, 0, 255, 255, 255)]
    [InlineData(30, 30, 30, 255, 255, 255)]
    [InlineData(240, 240, 240, 0, 0, 0)]
    [InlineData(164, 129, 74, 0, 0, 0)]
    [InlineData(105, 67, 47, 255, 255, 255)]
    public void ContrastColor_PicksWhicheverOfBlackOrWhiteContrastsMore(int r, int g, int b, int er, int eg, int eb) =>
        Assert.Equal(Color.FromArgb(255, er, eg, eb).ToArgb(), TranslateLayout.ContrastColor(Color.FromArgb(255, r, g, b)).ToArgb());

    [Fact]
    public void GrowToMinHeight_ExpandsTinyBoxAroundCenterAndClampsToImage()
    {
        var bounds = new RectangleF(0, 0, 200, 100);

        var centered = TranslateLayout.GrowToMinHeight(new RectangleF(10, 40, 80, 8), 16, bounds);
        Assert.Equal(10f, centered.X, 3);
        Assert.Equal(36f, centered.Y, 3);
        Assert.Equal(80f, centered.Width, 3);
        Assert.Equal(16f, centered.Height, 3);

        var atTop = TranslateLayout.GrowToMinHeight(new RectangleF(10, 0, 80, 8), 16, bounds);
        Assert.Equal(0f, atTop.Y, 3);
        Assert.Equal(16f, atTop.Height, 3);

        var atBottom = TranslateLayout.GrowToMinHeight(new RectangleF(10, 92, 80, 8), 16, bounds);
        Assert.Equal(84f, atBottom.Y, 3);
        Assert.Equal(16f, atBottom.Height, 3);

        var tall = new RectangleF(10, 20, 80, 20);
        Assert.Equal(tall, TranslateLayout.GrowToMinHeight(tall, 16, bounds));
    }

    [Fact]
    public void WrapAtFont_KeepsTheStartSizeAndWrapsAtBoxWidth()
    {
        // 20px 字号不缩：框宽 70 只放得下 "Hello"（60），换行成两行，总高 2×26=52 超过框高 40。
        var wrapped = TranslateLayout.WrapAtFont("Hello world", 70, 20, 40, FakeMeasure);

        Assert.Equal(["Hello", "world"], wrapped.Lines);
        Assert.Equal(26f, wrapped.LineHeight, 3);
        Assert.Equal(52f, wrapped.ContentHeight, 3);
        Assert.True(wrapped.Overflows);
    }

    [Fact]
    public void WrapAtFont_ReportsNoOverflowWhenLinesFitTheBoxHeight()
    {
        var wrapped = TranslateLayout.WrapAtFont("Hello", 400, 20, 60, FakeMeasure);

        Assert.Equal(["Hello"], wrapped.Lines);
        Assert.False(wrapped.Overflows);
    }

    [Fact]
    public void WrapAtFont_LongTranslationWrapsInsteadOfShrinking()
    {
        // 宽 100 高 22：旧 FitText 会把 20px 缩到约 15px 硬塞；现在保持 20px 折两行并标出溢出，由滚动条展示。
        var wrapped = TranslateLayout.WrapAtFont("Hello world", 100, 20, 22, FakeMeasure);

        Assert.Equal(["Hello", "world"], wrapped.Lines);
        Assert.Equal(26f, wrapped.LineHeight, 3);
        Assert.Equal(52f, wrapped.ContentHeight, 3);
        Assert.True(wrapped.Overflows);
    }

    [Fact]
    public void WidthToFitAtFont_GrowsRightJustEnoughToAvoidScrolling()
    {
        // "Hello world" 在 15px 字号下单行宽 99px、行高 19.5px ≤ 框高 22px；原框宽 60 要折两行放不下。
        var box = new RectangleF(10, 20, 60, 22);

        var width = TranslateLayout.WidthToFitAtFont("Hello world", box, 140, 15, FakeMeasure);

        Assert.NotNull(width);
        Assert.InRange(width.Value, 98.5f, 99.5f);
    }

    [Fact]
    public void WidthToFitAtFont_ReturnsNullWhenTheStartFontAlreadyFits()
    {
        var box = new RectangleF(10, 20, 100, 22);

        Assert.Null(TranslateLayout.WidthToFitAtFont("Hello", box, 300, 15, FakeMeasure));
    }

    [Fact]
    public void WidthToFitAtFont_ReturnsNullWhenNoWidthAvoidsScrolling()
    {
        // 字 20px 行高 26px，框高 22 连单行都放不下；再宽也只是滚动，不该白扩。
        var box = new RectangleF(0, 0, 60, 22);

        Assert.Null(TranslateLayout.WidthToFitAtFont("Hello world", box, 400, 20, FakeMeasure));
    }

    [Fact]
    public void WidthToFitAtFont_ReturnsNullWhenMaxWidthIsNoWider()
    {
        var box = new RectangleF(0, 0, 60, 22);

        Assert.Null(TranslateLayout.WidthToFitAtFont("Hello world", box, 60, 15, FakeMeasure));
    }

    [Fact]
    public void WrapLines_BreaksAtWordBoundariesAndDropsLeadingSpaces()
    {
        // px=10 时字符宽 6：一行 8 个字符，"one two"（7 字符）再加 " three" 就超宽。
        var lines = TranslateLayout.WrapLines("  one two three  ", 50, 10, FakeMeasure);

        Assert.Equal(["one two", "three"], lines);
    }

    [Fact]
    public void WrapLines_BreaksChineseBetweenCharacters()
    {
        // 每字约 6 宽，一行 5 个字。
        var lines = TranslateLayout.WrapLines("你好世界大家好", 31, 10, FakeMeasure);

        Assert.Equal(["你好世界大", "家好"], lines);
    }

    [Fact]
    public void WrapLines_SplitsAWordWiderThanTheWholeLine()
    {
        // 单字符宽 6，一行 4 个字符。
        var lines = TranslateLayout.WrapLines("abcdefghij", 24, 10, FakeMeasure);

        Assert.Equal(["abcd", "efgh", "ij"], lines);
    }

    [Fact]
    public void WrapLines_KeepsExplicitLineBreaks()
    {
        var lines = TranslateLayout.WrapLines("第一行\n第二行", 200, 10, FakeMeasure);

        Assert.Equal(["第一行", "第二行"], lines);
    }

    [Fact]
    public void WrapLines_CanUseNarrowerWidthsForLeadingLinesToAvoidTopRightIcons()
    {
        // px=10 字符宽 6：首行限 4 个字符宽度（24），之后恢复整宽（200）。
        var lines = TranslateLayout.WrapLines(
            "aaa bbb ccc ddd",
            200,
            10,
            FakeMeasure,
            line => line == 0 ? 24 : 200);

        Assert.Equal(["aaa", "bbb ccc ddd"], lines);
    }

    [Fact]
    public void BlockAt_ReturnsTheTopmostBlockUnderThePoint()
    {
        var image = new Size(1000, 1000);
        var lower = new TranslateBlock(100, 100, 500, 500, "a", "b", null, 0, false, null);
        var upper = new TranslateBlock(200, 200, 400, 400, "c", "d", null, 0, false, null);
        IReadOnlyList<TranslateBlock> blocks = [lower, upper];

        Assert.Equal(1, TranslateLayout.BlockAt(blocks, image, new Point(300, 300)));
        Assert.Equal(0, TranslateLayout.BlockAt(blocks, image, new Point(150, 150)));
        Assert.Equal(-1, TranslateLayout.BlockAt(blocks, image, new Point(600, 600)));
    }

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

    [Fact]
    public void TranslateLogPathFor_AddsTheDayToTheFileName() =>
        Assert.Equal("translate-2026-12-19.log", Path.GetFileName(TranslateLog.FilePathFor(new DateTime(2026, 12, 19))));

    // ---- 设置项 ----

    [Fact]
    public void TranslateSettings_DefaultToOffWithCtrlAltAAndTAndAutoTarget()
    {
        var settings = new AppSettings();

        Assert.False(settings.TranslateEnabled);
        Assert.Equal(KeyBinding.Combo(A, ctrl: true, alt: true), settings.TranslateScreenshotKey);
        Assert.Equal(KeyBinding.Combo(T, ctrl: true, alt: true), settings.TranslateWindowKey);
        Assert.Equal(TranslateProtocol.AutoTarget, settings.TranslateTarget);
        Assert.Equal(10, settings.TranslateOverlayFontPt);
        Assert.Equal(TranslateLayout.DefaultOverlayFontPt, settings.TranslateOverlayFontPt);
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
                TranslateOverlayFontPt = 18,
            };

            settings.Save(path);
            var loaded = AppSettings.Load(path);
            var text = File.ReadAllText(path);

            Assert.True(loaded.TranslateEnabled);
            Assert.Equal(settings.TranslateScreenshotKey, loaded.TranslateScreenshotKey);
            Assert.Equal(settings.TranslateWindowKey, loaded.TranslateWindowKey);
            Assert.Equal("ja", loaded.TranslateTarget);
            Assert.Equal(18, loaded.TranslateOverlayFontPt);
            Assert.DoesNotContain("apiKey", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("translateKey", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("translate-key", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(-3, 6)]
    [InlineData(3, 6)]
    [InlineData(18, 18)]
    [InlineData(999, 72)]
    public void TranslateOverlayFont_IsClampedWhenLoadingHandEditedSettings(int saved, int expected)
    {
        var path = TempFile(".json");
        try
        {
            File.WriteAllText(path, $$"""{"translateOverlayFontPt": {{saved}}}""");

            Assert.True(AppSettings.TryLoadFrom(path, out var imported));
            Assert.Equal(expected, imported.TranslateOverlayFontPt);
            Assert.Equal(expected, AppSettings.Load(path).TranslateOverlayFontPt);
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
            TranslateOverlayFontPt = 18,
        };
        var draft = live.Clone();
        draft.TranslateEnabled = false;
        draft.TranslateTarget = "fr";
        draft.TranslateScreenshotKey = KeyBinding.None;
        draft.TranslateOverlayFontPt = 14;

        Assert.True(live.TranslateEnabled);
        Assert.Equal(KeyBinding.Combo(S, ctrl: true, alt: true), live.TranslateScreenshotKey);
        Assert.Equal("de", live.TranslateTarget);
        Assert.Equal(18, live.TranslateOverlayFontPt);
        Assert.False(draft.TranslateEnabled);
        Assert.Equal(KeyBinding.Combo(Q, ctrl: true, alt: true), draft.TranslateWindowKey);
        Assert.Equal("fr", draft.TranslateTarget);
        Assert.Equal(14, draft.TranslateOverlayFontPt);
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
    public void Configure_PassesTranslateOverlayFontToTheManager()
    {
        using var hook = new LowLevelKeyboardHook { OnKeyDown = _ => false };
        using var manager = new TranslationManager(_ => { }, hook, _ => { });
        var field = typeof(TranslationManager).GetField("_overlayFontPt", BindingFlags.Instance | BindingFlags.NonPublic)!;

        manager.Configure(new AppSettings { TranslateEnabled = true, TranslateOverlayFontPt = 18 }, "key");
        Assert.Equal(18, (int)field.GetValue(manager)!);

        manager.Configure(new AppSettings { TranslateEnabled = true, TranslateOverlayFontPt = 999 }, "key");
        Assert.Equal(TranslateLayout.MaxOverlayFontPt, (int)field.GetValue(manager)!);

        manager.Configure(new AppSettings(), "key");
        Assert.Equal(TranslateLayout.DefaultOverlayFontPt, (int)field.GetValue(manager)!);
    }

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

    [Fact]
    public void AltOnlyTranslationKey_IsMarkedAsPlainAltAndDispatches()
    {
        using var hook = new LowLevelKeyboardHook { OnKeyDown = _ => false };
        var posted = new List<Action>();
        using var manager = new TranslationManager(posted.Add, hook, _ => { });
        manager.Configure(new AppSettings
        {
            TranslateEnabled = true,
            TranslateScreenshotKey = KeyBinding.Combo(D, alt: true),
            TranslateWindowKey = KeyBinding.None,
        }, "key");

        Assert.True(manager.UsesPlainAltShortcut);
        Assert.False(manager.UsesShiftedPlainAltShortcut);
        Assert.True(manager.OnKeyDown(Key(D, alt: true)));
        Assert.Single(posted);

        manager.Configure(new AppSettings
        {
            TranslateEnabled = true,
            TranslateScreenshotKey = KeyBinding.Combo(D, alt: true, shift: true),
        }, "key");
        Assert.True(manager.UsesPlainAltShortcut);
        Assert.True(manager.UsesShiftedPlainAltShortcut);

        manager.Configure(new AppSettings { TranslateEnabled = true }, "key");
        Assert.False(manager.UsesPlainAltShortcut);
        Assert.False(manager.UsesShiftedPlainAltShortcut);

        manager.Configure(new AppSettings
        {
            TranslateEnabled = false,
            TranslateScreenshotKey = KeyBinding.Combo(D, alt: true),
        }, "key");
        Assert.False(manager.UsesPlainAltShortcut);
    }

    [Fact]
    public void Hotkeys_ReArmOnNewPressAfterMissedKeyUp()
    {
        using var hook = new LowLevelKeyboardHook { OnKeyDown = _ => false };
        var posted = new List<Action>();
        using var manager = new TranslationManager(posted.Add, hook, _ => { });
        manager.Configure(new AppSettings
        {
            TranslateEnabled = true,
            TranslateScreenshotKey = KeyBinding.Combo(D, alt: true),
            TranslateWindowKey = KeyBinding.Combo(E, alt: true),
        }, "key");
        var now = 10_000L;
        manager.Clock = () => now;

        // 第一下 Alt+D 命中并派活，可它的抬起没传到钩子（这里不调 OnKeyUp）。
        Assert.True(manager.OnKeyDown(Key(D, alt: true)));
        Assert.Single(posted);

        // 按住不放的自动连发（相隔远小于 1.5 s）不算新按下，继续不重复派。
        now += 300;
        Assert.True(manager.OnKeyDown(Key(D, alt: true)));
        now += 300;
        Assert.True(manager.OnKeyDown(Key(D, alt: true)));
        Assert.Single(posted);

        // 隔了 1.5 s 以上又来 Alt+D：只能是抬起丢了之后的新按下，要重新派活，不能一直被「还按着」的记号吞掉没反应。
        now += 1500;
        Assert.True(manager.OnKeyDown(Key(D, alt: true)));
        Assert.Equal(2, posted.Count);

        // 新按下之后的连发又不重复；这次抬起正常送到，清掉记号。
        now += 100;
        Assert.True(manager.OnKeyDown(Key(D, alt: true)));
        Assert.Equal(2, posted.Count);
        manager.OnKeyUp(Key(D));

        // 记号清掉后立刻再按也是新按下，不必等满 1.5 s。
        now += 50;
        Assert.True(manager.OnKeyDown(Key(D, alt: true)));
        Assert.Equal(3, posted.Count);
        manager.OnKeyUp(Key(D));

        // 另一个快捷键（Alt+E）弹翻译窗口后 KeyUp 照常清记号，回来 Alt+D 立即生效。
        Assert.True(manager.OnKeyDown(Key(E, alt: true)));
        Assert.Equal(4, posted.Count);
        manager.OnKeyUp(Key(E));
        now += 10;
        Assert.True(manager.OnKeyDown(Key(D, alt: true)));
        Assert.Equal(5, posted.Count);
    }

    [Fact]
    public void AltHotkey_RecoversAfterMissedKeyUpThroughTheRealHook()
    {
        // 用户报的「按 Alt+D 没反应」：Alt+D 的 keydown 被吞掉，可 D 和 Alt 的抬起都没传到钩子
        // （钩子回调超时被系统跳过、锁屏/UAC 换桌面等）。旧代码随后每次 Alt+D 都被钩子的 _swallowed
        // 和调度层的 _heldVk 当成「还按着」吞掉、不派活；隔了远超连发间隔的新按下必须重新派活。
        TranslationManager? manager = null;
        var replay = new List<(uint Vk, uint Scan, bool Down)>();
        using var hook = new LowLevelKeyboardHook
        {
            OnKeyDown = key => manager!.OnKeyDown(key),
            OnKeyUp = key => manager!.OnKeyUp(key),
            DeferAlt = () => manager!.UsesPlainAltShortcut,
            ReplayKey = (vk, scan, down) => replay.Add((vk, scan, down)),
        };
        var posted = new List<Action>();
        manager = new TranslationManager(posted.Add, hook, _ => { });
        var now = 10_000L;
        hook.Clock = () => now;
        manager.Clock = () => now;
        manager.Configure(new AppSettings
        {
            TranslateEnabled = true,
            TranslateScreenshotKey = KeyBinding.Combo(D, alt: true),
            TranslateWindowKey = KeyBinding.Combo(E, alt: true),
        }, "key");

        const uint LAlt = 0xA4;

        // 按 Alt+D：物理 Alt 被扣住，D 命中并派活；这一次抬起没传到钩子（不补发 keyup）。
        Assert.Equal(1, FireKey(hook, LAlt, scan: 0x38));
        Assert.Equal(1, FireKey(hook, D, scan: 0x20));
        Assert.Single(posted);

        // 隔了 2 秒再按 Alt+D：新按下照样派活，不会被残留的吞键记号一直吞掉。
        now += 2_000;
        Assert.Equal(1, FireKey(hook, LAlt, scan: 0x38));
        Assert.Equal(1, FireKey(hook, D, scan: 0x20));
        Assert.Equal(2, posted.Count);

        // 这次抬起送到：D 抬起清掉调度层记号，Alt 抬起清掉扣着的 Alt。
        Assert.Equal(1, FireKey(hook, D, scan: 0x20, up: true));
        Assert.Equal(1, FireKey(hook, LAlt, scan: 0x38, up: true));

        // 之后正常节奏：立刻再按 Alt+D 生效，按住连发不重复派；Alt+E 弹翻译窗口照常。
        now += 100;
        Assert.Equal(1, FireKey(hook, LAlt, scan: 0x38));
        Assert.Equal(1, FireKey(hook, D, scan: 0x20));
        Assert.Equal(3, posted.Count);
        now += 200;
        Assert.Equal(1, FireKey(hook, D, scan: 0x20));
        Assert.Equal(3, posted.Count);
        Assert.Equal(1, FireKey(hook, D, scan: 0x20, up: true));
        Assert.Equal(1, FireKey(hook, LAlt, scan: 0x38, up: true));

        now += 50;
        Assert.Equal(1, FireKey(hook, LAlt, scan: 0x38));
        Assert.Equal(1, FireKey(hook, E, scan: 0x12));
        Assert.Equal(4, posted.Count);
        Assert.Equal(1, FireKey(hook, E, scan: 0x12, up: true));
        Assert.Equal(1, FireKey(hook, LAlt, scan: 0x38, up: true));

        // Alt+E 的抬起把记号清掉后，马上按 Alt+D 就有反应。
        now += 10;
        Assert.Equal(1, FireKey(hook, LAlt, scan: 0x38));
        Assert.Equal(1, FireKey(hook, D, scan: 0x20));
        Assert.Equal(5, posted.Count);
        Assert.Equal(1, FireKey(hook, D, scan: 0x20, up: true));
        Assert.Equal(1, FireKey(hook, LAlt, scan: 0x38, up: true));

        Assert.Empty(replay);
    }

    private static nint FireKey(LowLevelKeyboardHook hook, uint vk, bool up = false, uint scan = 0x1E)
    {
        var raw = new Native.KBDLLHOOKSTRUCT { vkCode = vk, scanCode = scan, flags = 0, dwExtraInfo = 0 };
        var memory = Marshal.AllocHGlobal(Marshal.SizeOf<Native.KBDLLHOOKSTRUCT>());
        try
        {
            Marshal.StructureToPtr(raw, memory, false);
            return hook.Proc(0, up ? Native.WM_KEYUP : Native.WM_KEYDOWN, memory);
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    private static KeyEvent Key(uint vk, bool ctrl = false, bool alt = false, bool shift = false) =>
        new(vk, 0, ctrl, alt, shift, false);

    private static TranslateBlock Block(int left, int top, int right, int bottom, string translation) =>
        new(left, top, right, bottom, "原文", translation, null, 0f, false, null);

    private static Bitmap WhiteCrop(int width = 1000, int height = 1000)
    {
        var crop = new Bitmap(width, height);
        using var g = Graphics.FromImage(crop);
        g.Clear(Color.White);
        return crop;
    }

    private static IList DrawnBlocks(TranslateOverlayForm form) =>
        (IList)typeof(TranslateOverlayForm)
            .GetField("_drawn", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(form)!;

    private static object DrawnProp(object drawn, string name) =>
        drawn.GetType()
            .GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(drawn)!;

    private static void DrawnSet(object drawn, string name, object value) =>
        drawn.GetType()
            .GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(drawn, value);

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            ExceptionDispatchInfo.Capture(error).Throw();
        }
    }

    private static string TempFile(string extension = ".txt") =>
        Path.Combine(Path.GetTempPath(), $"bobime-translate-{Guid.NewGuid():N}{extension}");
}
