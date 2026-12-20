using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using BobIme.Shell;
using BobIme.Shell.Interop;
using BobIme.Shell.Speech;
using BobIme.Shell.Translate;

namespace BobIme.Core.Tests;

/// <summary>
/// 可选翻译路线（本机 OCR + 必应网页翻译 / 微软翻译 / 讯飞机器翻译）里不联网的那几块：三家接口的签名、请求、回复解析和报错口径，
/// 凭据文件，长文本切块，引擎与文本翻译设置项，缺凭据提示，等待阶段的进度文案，以及本机 OCR 跑一张现画的图。
/// </summary>
public class TranslateEngineTests
{
    // ---- 微软翻译（Azure Translator v3） ----

    [Fact]
    public void Microsoft_MapLanguage_MapsEveryAppLanguageToTranslatorCode()
    {
        foreach (var language in TranslateProtocol.Languages)
        {
            var mapped = MicrosoftTranslateClient.MapLanguage(language.Code);
            Assert.False(string.IsNullOrEmpty(mapped), $"language {language.Code} should map");
            Assert.Equal(language.Code switch
            {
                "zh" => "zh-Hans",
                "tl" => "fil",
                _ => language.Code,
            }, mapped);
        }

        Assert.Equal("zh-Hans", MicrosoftTranslateClient.MapLanguage(" ZH "));
        Assert.Equal("zh-Hant", MicrosoftTranslateClient.MapLanguage("zh-hant"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("auto")]
    [InlineData("klingon")]
    public void Microsoft_MapLanguage_ReturnsNullForAutoAndUnknown(string? code) =>
        Assert.Null(MicrosoftTranslateClient.MapLanguage(code));

    [Fact]
    public void Microsoft_BuildUrlAndBody_TargetTheV3EndpointWithoutEscapingChinese()
    {
        Assert.Equal(
            "https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=zh-Hans",
            MicrosoftTranslateClient.BuildUrl("zh-Hans"));
        Assert.Equal(
            "https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=fil",
            MicrosoftTranslateClient.BuildUrl("fil"));

        var body = MicrosoftTranslateClient.BuildBody("你好 \"world\"");
        Assert.Contains("你好", body);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.Equal(1, doc.RootElement.GetArrayLength());
        Assert.Equal("你好 \"world\"", doc.RootElement[0].GetProperty("Text").GetString());
    }

    [Fact]
    public void Microsoft_ParseResponse_ReadsFirstNonEmptyTranslation()
    {
        const string one = """[{"detectedLanguage":{"language":"zh","score":1.0},"translations":[{"text":" Hello ","to":"en"}]}]""";
        Assert.Equal("Hello", MicrosoftTranslateClient.ParseResponse(one));

        const string several = """[{"translations":[{"text":" "},{"text":"Second"}]},{"translations":[{"text":"Third"}]}]""";
        Assert.Equal("Second", MicrosoftTranslateClient.ParseResponse(several));
    }

    [Fact]
    public void Microsoft_ParseResponse_EmptyTranslationsReportEmptyResult()
    {
        string[] empty =
        [
            """[{"translations":[{"text":"  "}]}]""",
            """[{"translations":[{"text":123}]}]""",
            """[{"translations":[]}]""",
        ];
        foreach (var json in empty)
        {
            var ex = Assert.Throws<TranslateException>(() => MicrosoftTranslateClient.ParseResponse(json));
            Assert.Equal("微软翻译返回了空结果", ex.Message);
            Assert.Equal("", ex.Code);
        }
    }

    [Fact]
    public void Microsoft_ParseResponse_BadShapesReportUnreadableResponse()
    {
        string[] bad =
        [
            "{oops",
            """{"hello":1}""",
            "[]",
            """[{"foo":1}]""",
            """[{"translations":"nope"}]""",
        ];
        foreach (var json in bad)
        {
            var ex = Assert.Throws<TranslateException>(() => MicrosoftTranslateClient.ParseResponse(json));
            Assert.Equal("微软翻译返回了看不懂的响应", ex.Message);
            Assert.Equal("", ex.Code);
        }
    }

    [Fact]
    public void Microsoft_ParseResponse_ErrorMessageObjectKeepsCodeAndMessage()
    {
        const string error = """{"error":{"code":400036,"message":"The request is invalid."}}""";
        var ex = Assert.Throws<TranslateException>(() => MicrosoftTranslateClient.ParseResponse(error));
        Assert.Equal("400036", ex.Code);
        Assert.Equal("微软翻译失败（The request is invalid.）", ex.Message);

        var longMessage = new string('x', 161);
        var longEx = Assert.Throws<TranslateException>(() => MicrosoftTranslateClient.ParseResponse(
            "{\"error\":{\"code\":400036,\"message\":\"" + longMessage + "\"}}"));
        Assert.Equal("400036", longEx.Code);
        Assert.Equal("微软翻译失败", longEx.Message);
    }

    [Fact]
    public void Microsoft_ParseErrorMessage_OnlyReadsErrorObject()
    {
        const string error = """{"error":{"code":400036,"message":" The request is invalid. "}}""";
        Assert.Equal("The request is invalid.", MicrosoftTranslateClient.ParseErrorMessage(error));
        Assert.Equal("", MicrosoftTranslateClient.ParseErrorMessage("""{"message":"nope"}"""));
        Assert.Equal("", MicrosoftTranslateClient.ParseErrorMessage("not json"));
    }

    [Fact]
    public void Microsoft_DescribeHttpError_ExplainsCommonStatuses()
    {
        Assert.Equal("微软翻译请求被拒绝（HTTP 400）：bad input", MicrosoftTranslateClient.DescribeHttpError(400, " bad input "));
        Assert.Equal("微软翻译请求被拒绝（HTTP 400）", MicrosoftTranslateClient.DescribeHttpError(400));
        Assert.Equal("微软翻译请求被拒绝（HTTP 400）", MicrosoftTranslateClient.DescribeHttpError(400, new string('x', 200)));
        Assert.Contains("密钥", MicrosoftTranslateClient.DescribeHttpError(401));
        Assert.Contains("区域", MicrosoftTranslateClient.DescribeHttpError(403));
        Assert.Contains("额度", MicrosoftTranslateClient.DescribeHttpError(429));
        Assert.Equal("微软翻译服务繁忙（HTTP 503），请稍后再试", MicrosoftTranslateClient.DescribeHttpError(503));
        Assert.Equal("微软翻译请求失败（HTTP 418）", MicrosoftTranslateClient.DescribeHttpError(418));
    }

    [Fact]
    public async Task Microsoft_TranslateTextAsync_StopsOnMissingKeyOrRegionBeforeRequesting()
    {
        var noKey = await Assert.ThrowsAsync<TranslateException>(() => MicrosoftTranslateClient.TranslateTextAsync(
            "hello", "zh", new MicrosoftTranslateCredential { Region = "eastasia" }, "测试", CancellationToken.None));
        Assert.Equal(MicrosoftTranslateClient.KeyNotice, noKey.Message);

        var noRegion = await Assert.ThrowsAsync<TranslateException>(() => MicrosoftTranslateClient.TranslateTextAsync(
            "hello", "zh", new MicrosoftTranslateCredential { Key = "key" }, "测试", CancellationToken.None));
        Assert.Equal(MicrosoftTranslateClient.RegionNotice, noRegion.Message);
    }

    // ---- 讯飞机器翻译（新） ----

    [Fact]
    public void Xfyun_SignatureAndUrl_MatchOfficialTestVector()
    {
        var apiKey = "apikey" + new string('X', 26);
        var apiSecret = "apisecret" + new string('X', 23);
        var date = "Thu, 18 Nov 2021 03:05:18 GMT";
        const string expectedAuthorization =
            "YXBpX2tleT0iYXBpa2V5WFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFgiLCBhbGdvcml0aG09ImhtYWMtc2hhMjU2IiwgaGVhZGVycz0iaG9zdCBkYXRlIHJlcXVlc3QtbGluZSIsIHNpZ25hdHVyZT0iZjFKQXJBNmt0aGVOUG9mUDRXWDgyNjRxTkZOQkE4SFpCMzFPL2RlSmN1Yz0i";

        Assert.Equal(date, XfyunTranslateClient.BuildDate(new DateTime(2021, 11, 18, 3, 5, 18, DateTimeKind.Utc)));
        Assert.Equal(expectedAuthorization, XfyunTranslateClient.BuildAuthorization(apiKey, apiSecret, date));

        var url = XfyunTranslateClient.BuildUrl(apiKey, apiSecret, date);
        Assert.StartsWith("https://itrans.xf-yun.com/v1/its?authorization=", url);
        Assert.Contains(Uri.EscapeDataString(expectedAuthorization), url);
        Assert.Contains("&host=itrans.xf-yun.com&date=Thu%2C%2018%20Nov%202021%2003%3A05%3A18%20GMT", url);
        Assert.DoesNotContain(" ", url);
    }

    [Fact]
    public void Xfyun_BuildBody_SendsBase64TextAndItsParameters()
    {
        var body = XfyunTranslateClient.BuildBody("app-123", "cn", "en", "你好，世界");
        Assert.DoesNotContain("你好", body);

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("app-123", root.GetProperty("header").GetProperty("app_id").GetString());
        Assert.Equal(3, root.GetProperty("header").GetProperty("status").GetInt32());

        var its = root.GetProperty("parameter").GetProperty("its");
        Assert.Equal("cn", its.GetProperty("from").GetString());
        Assert.Equal("en", its.GetProperty("to").GetString());
        Assert.Equal(JsonValueKind.Object, its.GetProperty("result").ValueKind);

        var input = root.GetProperty("payload").GetProperty("input_data");
        Assert.Equal("utf8", input.GetProperty("encoding").GetString());
        Assert.Equal(3, input.GetProperty("status").GetInt32());
        var encoded = input.GetProperty("text").GetString()!;
        Assert.Equal("你好，世界", Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
    }

    [Fact]
    public void Xfyun_MapLanguage_CoversOnlySupportedLanguages()
    {
        Assert.Equal("cn", XfyunTranslateClient.MapLanguage("zh"));
        Assert.Equal("en", XfyunTranslateClient.MapLanguage("en"));
        Assert.Equal("ja", XfyunTranslateClient.MapLanguage("JA"));
        Assert.Equal("tl", XfyunTranslateClient.MapLanguage("tl"));
        Assert.Equal("hi", XfyunTranslateClient.MapLanguage("hi"));
        Assert.Null(XfyunTranslateClient.MapLanguage(null));
        Assert.Null(XfyunTranslateClient.MapLanguage("auto"));
        Assert.Null(XfyunTranslateClient.MapLanguage("klingon"));

        string[] unsupported = ["pt", "it", "da", "nb", "fi", "hr", "zh-Hant"];
        foreach (var code in unsupported)
        {
            Assert.Null(XfyunTranslateClient.MapLanguage(code));
        }

        Assert.Equal(25, TranslateProtocol.Languages.Count(l => XfyunTranslateClient.MapLanguage(l.Code) is not null));
    }

    [Theory]
    [InlineData("你好，世界", "cn")]
    [InlineData("こんにちは世界", "ja")]
    [InlineData("안녕하세요", "ko")]
    [InlineData("Привет мир", "ru")]
    [InlineData("Привіт світ", "uk")]
    [InlineData("مرحبا بالعالم", "ar")]
    [InlineData("สวัสดี", "th")]
    [InlineData("שלום", "he")]
    [InlineData("नमस्ते", "hi")]
    [InlineData("Γειά σου", "el")]
    [InlineData("Hello world", "en")]
    [InlineData("12345", "en")]
    public void Xfyun_DetectSource_GuessesFromScript(string text, string expected) =>
        Assert.Equal(expected, XfyunTranslateClient.DetectSource(text));

    [Fact]
    public void Xfyun_ResolvePair_OnlyAllowsChineseWithOtherLanguages()
    {
        Assert.Equal(("cn", "en"), XfyunTranslateClient.ResolvePair("en", "你好，世界"));
        Assert.Equal(("en", "cn"), XfyunTranslateClient.ResolvePair("zh", "Hello world"));
        Assert.Equal(("ja", "cn"), XfyunTranslateClient.ResolvePair("zh", "こんにちは"));
        Assert.Equal(("uk", "cn"), XfyunTranslateClient.ResolvePair("zh", "Привіт світ"));

        var sameChinese = Assert.Throws<TranslateException>(() => XfyunTranslateClient.ResolvePair("zh", "你好"));
        Assert.Equal("原文已经是简体中文，不需要翻译", sameChinese.Message);
        Assert.Equal("", sameChinese.Code);

        var sameEnglish = Assert.Throws<TranslateException>(() => XfyunTranslateClient.ResolvePair("en", "Hello world"));
        Assert.Equal("原文看起来已经是英语，不需要翻译", sameEnglish.Message);

        var foreign = Assert.Throws<TranslateException>(() => XfyunTranslateClient.ResolvePair("ja", "Hello world"));
        Assert.Equal(
            "讯飞机器翻译只能在中外文之间互译，不能把英语译成日语；请改用微软翻译，或在设置里换一种翻译语言",
            foreign.Message);

        var foreignToForeign = Assert.Throws<TranslateException>(() => XfyunTranslateClient.ResolvePair("en", "Привіт світ"));
        Assert.Equal(
            "讯飞机器翻译只能在中外文之间互译，不能把乌克兰语译成英语；请改用微软翻译，或在设置里换一种翻译语言",
            foreignToForeign.Message);

        var unsupported = Assert.Throws<TranslateException>(() => XfyunTranslateClient.ResolvePair("pt", "你好"));
        Assert.Equal(
            "讯飞机器翻译不支持译成葡萄牙语，请改用微软翻译，或在设置里换一种翻译语言",
            unsupported.Message);
        Assert.Equal("", unsupported.Code);
    }

    [Fact]
    public void Xfyun_ParseResponse_DecodesBase64Envelope()
    {
        const string inner = """{"trans_result":{"dst":" Hello ","src":"你好"},"from":"cn","to":"en"}""";
        Assert.Equal("Hello", XfyunTranslateClient.ParseResponse(XfyunReply(0, "success", B64(inner))));
    }

    [Fact]
    public void Xfyun_ParseResponse_HeaderErrorKeepsCodeAndMessage()
    {
        var withMessage = Assert.Throws<TranslateException>(() =>
            XfyunTranslateClient.ParseResponse(XfyunReply(10163, "invalid appid", null)));
        Assert.Equal("10163", withMessage.Code);
        Assert.Equal("讯飞机器翻译失败（错误码 10163：invalid appid）", withMessage.Message);

        var withoutMessage = Assert.Throws<TranslateException>(() =>
            XfyunTranslateClient.ParseResponse(XfyunReply(10999, "", null)));
        Assert.Equal("10999", withoutMessage.Code);
        Assert.Equal("讯飞机器翻译失败（错误码 10999）", withoutMessage.Message);
    }

    [Fact]
    public void Xfyun_ParseResponse_NoLicenseExplainsHowToClaimQuota()
    {
        var ex = Assert.Throws<TranslateException>(() =>
            XfyunTranslateClient.ParseResponse("""{"header":{"code":11200,"message":"licc failed","sid":"its000eac0d@dx"}}"""));
        Assert.Equal("11200", ex.Code);
        Assert.Contains("没有可用授权或字符量", ex.Message);
        Assert.Contains("www.xfyun.cn/services/xftrans", ex.Message);
    }

    [Fact]
    public void Xfyun_TryParseHeaderError_ReadsBusinessErrorEnvelopeOnly()
    {
        Assert.True(XfyunTranslateClient.TryParseHeaderError(
            """{"header":{"code":11200,"message":" licc failed ","sid":"x"}}""", out var code, out var message));
        Assert.Equal(11200, code);
        Assert.Equal("licc failed", message);

        Assert.False(XfyunTranslateClient.TryParseHeaderError(XfyunReply(0, "success", null), out _, out _));
        Assert.False(XfyunTranslateClient.TryParseHeaderError("""{"message":"Unauthorized"}""", out _, out _));
        Assert.False(XfyunTranslateClient.TryParseHeaderError("not json", out _, out _));
        Assert.False(XfyunTranslateClient.TryParseHeaderError("[]", out _, out _));
    }

    [Fact]
    public void Xfyun_ParseResponse_BadShapesReportUnreadableResponse()
    {
        string[] bad =
        [
            "{oops",
            "[]",
            "{\"payload\":{\"result\":{\"text\":\"" + B64("{}") + "\"}}}",
            XfyunReply(0, "success", null),
            XfyunReply(0, "success", "!!!not-base64!!!"),
            XfyunReply(0, "success", B64("not json")),
            XfyunReply(0, "success", B64("""{"trans_result":"nope"}""")),
            XfyunReply(0, "success", B64("""{"result":{"dst":"x"}}""")),
        ];
        foreach (var json in bad)
        {
            var ex = Assert.Throws<TranslateException>(() => XfyunTranslateClient.ParseResponse(json));
            Assert.Equal("讯飞机器翻译返回了看不懂的响应", ex.Message);
            Assert.Equal("", ex.Code);
        }
    }

    [Fact]
    public void Xfyun_ParseResponse_EmptyResultReportsEmptyResult()
    {
        string[] empty =
        [
            XfyunReply(0, "success", ""),
            XfyunReply(0, "success", B64("""{"trans_result":{"dst":"  ","src":"你好"}}""")),
            XfyunReply(0, "success", B64("""{"trans_result":{"src":"你好"}}""")),
        ];
        foreach (var json in empty)
        {
            var ex = Assert.Throws<TranslateException>(() => XfyunTranslateClient.ParseResponse(json));
            Assert.Equal("讯飞机器翻译返回了空结果", ex.Message);
            Assert.Equal("", ex.Code);
        }
    }

    [Fact]
    public void Xfyun_ParseMessage_And_DescribeHttpError()
    {
        Assert.Equal("Unauthorized", XfyunTranslateClient.ParseMessage("""{"message":" Unauthorized "}"""));
        Assert.Equal("", XfyunTranslateClient.ParseMessage("""{"error":"x"}"""));
        Assert.Equal("", XfyunTranslateClient.ParseMessage("not json"));

        Assert.Contains("鉴权失败", XfyunTranslateClient.DescribeHttpError(401));
        Assert.Contains("鉴权失败", XfyunTranslateClient.DescribeHttpError(403, "HMAC signature does not match"));
        Assert.Contains("时间偏差", XfyunTranslateClient.DescribeHttpError(403, "a valid date or x-date header is required"));
        Assert.Contains("额度", XfyunTranslateClient.DescribeHttpError(429));
        Assert.Equal("讯飞机器翻译服务繁忙（HTTP 502），请稍后再试", XfyunTranslateClient.DescribeHttpError(502));
        Assert.Equal("讯飞机器翻译请求失败（HTTP 418）：teapot", XfyunTranslateClient.DescribeHttpError(418, " teapot "));
        Assert.Equal("讯飞机器翻译请求失败（HTTP 418）", XfyunTranslateClient.DescribeHttpError(418));
        Assert.Equal("讯飞机器翻译请求失败（HTTP 418）", XfyunTranslateClient.DescribeHttpError(418, new string('x', 200)));
    }

    [Fact]
    public void Xfyun_Redact_HidesAuthorizationToken()
    {
        const string message = "connect failed: https://itrans.xf-yun.com/v1/its?authorization=YWJj%2B%2F&host=itrans.xf-yun.com&date=Thu";
        var hidden = XfyunTranslateClient.Redact(message);
        Assert.Equal("connect failed: https://itrans.xf-yun.com/v1/its?authorization=<hidden>", hidden);
        Assert.DoesNotContain("YWJj", hidden);

        Assert.Equal(
            "url \"https://x/?authorization=<hidden>\" tail",
            XfyunTranslateClient.Redact("url \"https://x/?authorization=secret\" tail"));
        Assert.Equal("plain message", XfyunTranslateClient.Redact("plain message"));
        Assert.Equal("", XfyunTranslateClient.Redact(null));
    }

    [Theory]
    [InlineData("", "key", "secret")]
    [InlineData("app", "", "secret")]
    [InlineData("app", "key", "")]
    public async Task Xfyun_TranslateTextAsync_StopsOnMissingCredentialBeforeRequesting(string appId, string apiKey, string apiSecret)
    {
        var ex = await Assert.ThrowsAsync<TranslateException>(() => XfyunTranslateClient.TranslateTextAsync(
            "你好", "en",
            new XfyunTranslateCredential { AppId = appId, ApiKey = apiKey, ApiSecret = apiSecret },
            "测试", CancellationToken.None));
        Assert.Equal(XfyunTranslateClient.MissingCredentialNotice, ex.Message);
    }

    // ---- 必应网页翻译（免 Key） ----

    [Fact]
    public void Bing_MapLanguage_MapsEveryAppLanguageToBingCode()
    {
        foreach (var language in TranslateProtocol.Languages)
        {
            var mapped = BingWebTranslateClient.MapLanguage(language.Code);
            Assert.False(string.IsNullOrEmpty(mapped), $"language {language.Code} should map");
            Assert.Equal(language.Code switch
            {
                "zh" => "zh-Hans",
                "tl" => "fil",
                _ => language.Code,
            }, mapped);
        }

        Assert.Equal("zh-Hans", BingWebTranslateClient.MapLanguage(" ZH "));
        Assert.Equal("zh-Hant", BingWebTranslateClient.MapLanguage("zh-hant"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("auto")]
    [InlineData("klingon")]
    public void Bing_MapLanguage_ReturnsNullForAutoAndUnknown(string? code) =>
        Assert.Null(BingWebTranslateClient.MapLanguage(code));

    [Fact]
    public void Bing_ParsePage_ReadsTokenKeyIgAndExpiry()
    {
        var now = new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
        const string html = """
            <html><script>
            var params_AbusePreventionHelper = [1797722173090,"8ea2vBJ5d2tNxcXuiIb3rcDwCVPgOQVV",3600000];
            IG:"31AF751544074EAE9DEA5D0A2C1CBFF7";
            </script></html>
            """;

        var session = BingWebTranslateClient.ParsePage(html, now);
        Assert.Equal("8ea2vBJ5d2tNxcXuiIb3rcDwCVPgOQVV", session.Token);
        Assert.Equal("1797722173090", session.Key);
        Assert.Equal("31AF751544074EAE9DEA5D0A2C1CBFF7", session.Ig);
        Assert.Equal(now.AddMinutes(59), session.ExpiresAt);

        // 有效期不到两分钟时不留缓冲，直接按页面给的有效期算
        const string shortHtml = """var params_AbusePreventionHelper = [1797722173090,"tok",60000]; IG:"ABCDEF01";""";
        Assert.Equal(now.AddSeconds(60), BingWebTranslateClient.ParsePage(shortHtml, now).ExpiresAt);
    }

    [Fact]
    public void Bing_ParsePage_ThrowsFriendlyErrorWhenPageChanges()
    {
        var now = DateTimeOffset.UtcNow;
        var noToken = Assert.Throws<TranslateException>(() => BingWebTranslateClient.ParsePage("<html>no session here</html>", now));
        Assert.Contains("改版", noToken.Message);
        Assert.Contains("微软翻译", noToken.Message);

        var noIg = Assert.Throws<TranslateException>(() => BingWebTranslateClient.ParsePage(
            """var params_AbusePreventionHelper = [1797722173090,"tok",3600000];""", now));
        Assert.Contains("改版", noIg.Message);
    }

    [Fact]
    public void Bing_BuildUrlAndFields_TargetTranslateEndpoint()
    {
        Assert.Equal(
            "https://www.bing.com/ttranslatev3?isVertical=1&&IG=31AF751544074EAE9DEA5D0A2C1CBFF7&IID=translator.5028",
            BingWebTranslateClient.BuildTranslateUrl("31AF751544074EAE9DEA5D0A2C1CBFF7"));

        var session = new BingSession("tok", "1797722173090", "IG1", DateTimeOffset.UtcNow);
        var fields = BingWebTranslateClient.BuildFields("你好 \"world\"", "en", session).ToDictionary(f => f.Key, f => f.Value);
        Assert.Equal("auto-detect", fields["fromLang"]);
        Assert.Equal("你好 \"world\"", fields["text"]);
        Assert.Equal("en", fields["to"]);
        Assert.Equal("tok", fields["token"]);
        Assert.Equal("1797722173090", fields["key"]);
    }

    [Fact]
    public void Bing_ParseResponse_ReadsFirstNonEmptyTranslation()
    {
        const string json = """[{"translations":[{"text":"  ","to":"en"},{"text":" 你好，世界 ","to":"zh-Hans"}],"detectedLanguage":{"language":"en"}}]""";
        Assert.Equal("你好，世界", BingWebTranslateClient.ParseResponse(json));
        Assert.Equal("第一行\n第二行", BingWebTranslateClient.ParseResponse("""[{"translations":[{"text":"第一行\n第二行"}]}]"""));
    }

    [Theory]
    [InlineData("""[]""", "必应网页翻译返回了看不懂的响应")]
    [InlineData("""[{"translations":[]}]""", "必应网页翻译返回了空结果")]
    [InlineData("""[{"translations":[{"text":"  "}]}]""", "必应网页翻译返回了空结果")]
    [InlineData("not json", "必应网页翻译返回了看不懂的响应")]
    [InlineData("""{"foo":"bar"}""", "必应网页翻译返回了看不懂的响应")]
    public void Bing_ParseResponse_BadShapesThrowFriendlyErrors(string json, string message)
    {
        var ex = Assert.Throws<TranslateException>(() => BingWebTranslateClient.ParseResponse(json));
        Assert.Equal(message, ex.Message);
        Assert.Equal("", ex.Code);
    }

    [Fact]
    public void Bing_ParseResponse_StatusCodeAndCaptcha()
    {
        var rejected = Assert.Throws<TranslateException>(() => BingWebTranslateClient.ParseResponse("""{"statusCode":400,"errorMessage":"bad to"}"""));
        Assert.Equal("400", rejected.Code);
        Assert.Equal("必应网页翻译请求被拒绝（bad to）", rejected.Message);

        var noDetail = Assert.Throws<TranslateException>(() => BingWebTranslateClient.ParseResponse("""{"statusCode":400,"errorMessage":""}"""));
        Assert.Equal("必应网页翻译请求被拒绝（状态 400）", noDetail.Message);

        var captcha = Assert.Throws<TranslateException>(() => BingWebTranslateClient.ParseResponse("""{"ShowCaptcha":true}"""));
        Assert.Equal("captcha", captcha.Code);
        Assert.Contains("人机验证", captcha.Message);

        var denied = Assert.Throws<TranslateException>(() => BingWebTranslateClient.ParseResponse("""{"ShowCaptcha":false}"""));
        Assert.Contains("微软翻译", denied.Message);
    }

    [Fact]
    public void Bing_DescribeHttpError_ExplainsFailures()
    {
        Assert.Contains("微软翻译", BingWebTranslateClient.DescribeHttpError(401));
        Assert.Contains("微软翻译", BingWebTranslateClient.DescribeHttpError(403));
        Assert.Contains("频繁", BingWebTranslateClient.DescribeHttpError(429));
        Assert.Equal("必应网页翻译服务繁忙（HTTP 503），请稍后再试", BingWebTranslateClient.DescribeHttpError(503));
        Assert.Equal("必应网页翻译请求失败（HTTP 418）", BingWebTranslateClient.DescribeHttpError(418));
    }

    // ---- 路由 ----

    [Fact]
    public async Task TextTranslateRouter_RoutesToTheChosenProviderBeforeAnyRequest()
    {
        var microsoft = await Assert.ThrowsAsync<TranslateException>(() => TextTranslateRouter.TranslateAsync(
            TranslateTextProvider.Microsoft, "hello", "zh",
            new MicrosoftTranslateCredential(), XfyunTranslateCredential.Empty, "测试", CancellationToken.None));
        Assert.Equal(MicrosoftTranslateClient.KeyNotice, microsoft.Message);

        var xfyun = await Assert.ThrowsAsync<TranslateException>(() => TextTranslateRouter.TranslateAsync(
            TranslateTextProvider.Xfyun, "hello", "zh",
            new MicrosoftTranslateCredential(), XfyunTranslateCredential.Empty, "测试", CancellationToken.None));
        Assert.Equal(XfyunTranslateClient.MissingCredentialNotice, xfyun.Message);
    }

    [Fact]
    public void TextTranslateRouter_NamesAndCredentialNoticesCoverAllProviders()
    {
        Assert.Equal("必应网页翻译", TextTranslateRouter.ProviderName(TranslateTextProvider.Bing));
        Assert.Equal(MicrosoftTranslateClient.Name, TextTranslateRouter.ProviderName(TranslateTextProvider.Microsoft));
        Assert.Equal(XfyunTranslateClient.Name, TextTranslateRouter.ProviderName(TranslateTextProvider.Xfyun));

        Assert.Equal("", TextTranslateRouter.MissingCredentialNotice(
            TranslateTextProvider.Bing, MicrosoftTranslateCredential.Empty, XfyunTranslateCredential.Empty));
        Assert.Equal("", TextTranslateRouter.MissingCredentialNotice(TranslateTextProvider.Bing, null, null));
        Assert.Equal(MicrosoftTranslateClient.KeyNotice, TextTranslateRouter.MissingCredentialNotice(
            TranslateTextProvider.Microsoft, MicrosoftTranslateCredential.Empty, null));
        Assert.Equal(XfyunTranslateClient.MissingCredentialNotice, TextTranslateRouter.MissingCredentialNotice(
            TranslateTextProvider.Xfyun, null, XfyunTranslateCredential.Empty));
    }

    // ---- 凭据文件 ----

    [Fact]
    public void MicrosoftCredential_RoundTripsTrimsDeletesAndToleratesCorruption()
    {
        var path = TempFile(".json");
        try
        {
            MicrosoftTranslateCredential.Save(new MicrosoftTranslateCredential { Key = " ms-key \n", Region = " eastasia " }, path);
            Assert.True(File.Exists(path));
            var raw = File.ReadAllText(path);
            Assert.Contains("\"key\": \"ms-key\"", raw);
            Assert.Contains("\"region\": \"eastasia\"", raw);
            Assert.Equal(
                new MicrosoftTranslateCredential { Key = "ms-key", Region = "eastasia" },
                MicrosoftTranslateCredential.Load(path));

            MicrosoftTranslateCredential.Save(new MicrosoftTranslateCredential { Key = "only-key" }, path);
            Assert.Equal(
                new MicrosoftTranslateCredential { Key = "only-key", Region = "" },
                MicrosoftTranslateCredential.Load(path));

            MicrosoftTranslateCredential.Save(MicrosoftTranslateCredential.Empty, path);
            Assert.False(File.Exists(path));
            Assert.Equal(MicrosoftTranslateCredential.Empty, MicrosoftTranslateCredential.Load(path));

            File.WriteAllText(path, "{broken");
            Assert.Equal(MicrosoftTranslateCredential.Empty, MicrosoftTranslateCredential.Load(path));

            var cleaned = new MicrosoftTranslateCredential { Key = null!, Region = null! }.Clean();
            Assert.Equal("", cleaned.Key);
            Assert.Equal("", cleaned.Region);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void XfyunCredential_RoundTripsTrimsDeletesAndToleratesCorruption()
    {
        var path = TempFile(".json");
        try
        {
            XfyunTranslateCredential.Save(new XfyunTranslateCredential
            {
                AppId = " app-1 ",
                ApiKey = " key-1\n",
                ApiSecret = " secret-1 ",
            }, path);
            Assert.True(File.Exists(path));
            var raw = File.ReadAllText(path);
            Assert.Contains("\"appId\": \"app-1\"", raw);
            Assert.Contains("\"apiKey\": \"key-1\"", raw);
            Assert.Contains("\"apiSecret\": \"secret-1\"", raw);
            Assert.Equal(
                new XfyunTranslateCredential { AppId = "app-1", ApiKey = "key-1", ApiSecret = "secret-1" },
                XfyunTranslateCredential.Load(path));

            XfyunTranslateCredential.Save(new XfyunTranslateCredential { AppId = "app-1", ApiKey = "key-1" }, path);
            Assert.True(File.Exists(path));
            Assert.Equal(
                new XfyunTranslateCredential { AppId = "app-1", ApiKey = "key-1", ApiSecret = "" },
                XfyunTranslateCredential.Load(path));

            XfyunTranslateCredential.Save(XfyunTranslateCredential.Empty, path);
            Assert.False(File.Exists(path));
            Assert.Equal(XfyunTranslateCredential.Empty, XfyunTranslateCredential.Load(path));

            File.WriteAllText(path, "{broken");
            Assert.Equal(XfyunTranslateCredential.Empty, XfyunTranslateCredential.Load(path));

            var cleaned = new XfyunTranslateCredential { AppId = null!, ApiKey = null!, ApiSecret = null! }.Clean();
            Assert.Equal("", cleaned.AppId);
            Assert.Equal("", cleaned.ApiKey);
            Assert.Equal("", cleaned.ApiSecret);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CredentialFiles_AreAllSeparateFiles()
    {
        var paths = new[]
        {
            AppSettings.FilePath,
            TranslateCredential.FilePath,
            VoiceCredential.FilePath,
            MicrosoftTranslateCredential.FilePath,
            XfyunTranslateCredential.FilePath,
        };
        Assert.Equal(5, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("translate-ms.txt", Path.GetFileName(MicrosoftTranslateCredential.FilePath));
        Assert.Equal("translate-xfyun.txt", Path.GetFileName(XfyunTranslateCredential.FilePath));
    }

    // ---- 长文本切块 ----

    [Fact]
    public void TranslateChunks_ShortTextStaysWhole()
    {
        var (parts, joiner) = TranslateChunks.Split("你好，世界", 10);
        Assert.Equal(["你好，世界"], parts);
        Assert.Equal("", joiner);

        var (exact, exactJoiner) = TranslateChunks.Split("12345", 5);
        Assert.Equal(["12345"], exact);
        Assert.Equal("", exactJoiner);
    }

    [Fact]
    public void TranslateChunks_SplitsLongTextOnLineBreaksAndRejoinsWithNewlines()
    {
        const string text = "第一行\n第二行\n第三行";
        var (parts, joiner) = TranslateChunks.Split(text, 8);
        Assert.Equal(["第一行\n第二行", "第三行"], parts);
        Assert.Equal("\n", joiner);
        Assert.All(parts, p => Assert.True(p.Length <= 8));
        Assert.Equal(text, string.Join(joiner, parts));

        var (crlfParts, crlfJoiner) = TranslateChunks.Split("aa\r\nbb\r\ncc", 6);
        Assert.Equal(["aa\nbb", "cc"], crlfParts);
        Assert.Equal("\n", crlfJoiner);
        Assert.Equal("aa\nbb\ncc", string.Join(crlfJoiner, crlfParts));
    }

    [Fact]
    public void TranslateChunks_HardSplitsAnOverlongLineWithoutAddingJoiner()
    {
        var (parts, joiner) = TranslateChunks.Split("abcdefghijkl", 5);
        Assert.Equal(["abcde", "fghij", "kl"], parts);
        Assert.Equal("", joiner);
        Assert.Equal("abcdefghijkl", string.Join(joiner, parts));

        var mixed = "short\n" + new string('x', 12) + "\ntail";
        var (mixedParts, mixedJoiner) = TranslateChunks.Split(mixed, 6);
        Assert.Equal("", mixedJoiner);
        Assert.Equal(mixed, string.Join(mixedJoiner, mixedParts));
        Assert.All(mixedParts, p => Assert.True(p.Length <= 6));
        Assert.True(mixedParts.Length > 2);
    }

    [Fact]
    public void TranslateChunks_RejectNonPositiveLimits()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TranslateChunks.Split("abc", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => TranslateChunks.Split("abc", -3));
    }

    // ---- 设置项 ----

    [Fact]
    public void TranslateEngineSettings_DefaultToDoubaoAndMicrosoft()
    {
        var settings = new AppSettings();
        Assert.Equal(TranslateEngine.Doubao, settings.TranslateEngine);
        Assert.Equal(TranslateTextProvider.Microsoft, settings.TranslateTextProvider);
    }

    [Fact]
    public void TranslateEngineSettings_RoundTripLocalOcrAndProviderWithoutCredentials()
    {
        var path = TempFile(".json");
        try
        {
            var settings = new AppSettings
            {
                TranslateEnabled = true,
                TranslateEngine = TranslateEngine.LocalOcr,
                TranslateTextProvider = TranslateTextProvider.Xfyun,
            };
            settings.Save(path);

            var text = File.ReadAllText(path);
            var loaded = AppSettings.Load(path);
            Assert.Equal(TranslateEngine.LocalOcr, loaded.TranslateEngine);
            Assert.Equal(TranslateTextProvider.Xfyun, loaded.TranslateTextProvider);
            Assert.Contains("\"translateEngine\": 1", text);
            Assert.Contains("\"translateTextProvider\": 1", text);
            foreach (var needle in new[] { "apiKey", "apiSecret", "appId", "region", "translate-ms", "translate-xfyun" })
            {
                Assert.DoesNotContain(needle, text, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TranslateEngineSettings_RoundTripLocalOcrWithBingProvider()
    {
        var path = TempFile(".json");
        try
        {
            var settings = new AppSettings
            {
                TranslateEnabled = true,
                TranslateEngine = TranslateEngine.LocalOcr,
                TranslateTextProvider = TranslateTextProvider.Bing,
            };
            settings.Save(path);

            var text = File.ReadAllText(path);
            var loaded = AppSettings.Load(path);
            Assert.Equal(TranslateEngine.LocalOcr, loaded.TranslateEngine);
            Assert.Equal(TranslateTextProvider.Bing, loaded.TranslateTextProvider);
            Assert.Contains("\"translateEngine\": 1", text);
            Assert.Contains("\"translateTextProvider\": 2", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("""{"translateEngine": 99, "translateTextProvider": -5}""", TranslateEngine.Doubao, TranslateTextProvider.Microsoft)]
    [InlineData("""{"translateEngine": 1, "translateTextProvider": 1}""", TranslateEngine.LocalOcr, TranslateTextProvider.Xfyun)]
    [InlineData("""{"translateEngine": 1, "translateTextProvider": 2}""", TranslateEngine.LocalOcr, TranslateTextProvider.Bing)]
    [InlineData("""{"translateEngine": 1, "translateTextProvider": 99}""", TranslateEngine.LocalOcr, TranslateTextProvider.Microsoft)]
    [InlineData("""{"translateEngine": 0, "translateTextProvider": 0}""", TranslateEngine.Doubao, TranslateTextProvider.Microsoft)]
    public void TranslateEngineSettings_HandEditedEnumValuesNormalize(
        string json, TranslateEngine engine, TranslateTextProvider provider)
    {
        var path = TempFile(".json");
        try
        {
            File.WriteAllText(path, json);
            var loaded = AppSettings.Load(path);
            Assert.Equal(engine, loaded.TranslateEngine);
            Assert.Equal(provider, loaded.TranslateTextProvider);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TranslateEngineSettings_CloneCopiesEngineAndProviderIndependently()
    {
        var settings = new AppSettings
        {
            TranslateEngine = TranslateEngine.LocalOcr,
            TranslateTextProvider = TranslateTextProvider.Xfyun,
        };
        var clone = settings.Clone();
        Assert.Equal(TranslateEngine.LocalOcr, clone.TranslateEngine);
        Assert.Equal(TranslateTextProvider.Xfyun, clone.TranslateTextProvider);

        clone.TranslateEngine = TranslateEngine.Doubao;
        clone.TranslateTextProvider = TranslateTextProvider.Microsoft;
        Assert.Equal(TranslateEngine.LocalOcr, settings.TranslateEngine);
        Assert.Equal(TranslateTextProvider.Xfyun, settings.TranslateTextProvider);
    }

    // ---- 缺凭据提示 ----

    [Fact]
    public void Manager_MissingCredentialNotice_FollowsEngineAndProvider()
    {
        using var hook = new LowLevelKeyboardHook { OnKeyDown = _ => false };
        using var manager = new TranslationManager(_ => { }, hook, _ => { });

        manager.Configure(new AppSettings(), "");
        Assert.Equal(TranslationManager.MissingKeyNotice, manager.MissingCredentialNotice());

        manager.Configure(new AppSettings(), "doubao-key");
        Assert.Equal("", manager.MissingCredentialNotice());

        var microsoft = new AppSettings
        {
            TranslateEngine = TranslateEngine.LocalOcr,
            TranslateTextProvider = TranslateTextProvider.Microsoft,
        };
        manager.Configure(microsoft, "doubao-key", new MicrosoftTranslateCredential { Key = "k" });
        Assert.Equal(MicrosoftTranslateClient.RegionNotice, manager.MissingCredentialNotice());
        manager.Configure(microsoft, "", new MicrosoftTranslateCredential { Region = "eastasia" });
        Assert.Equal(MicrosoftTranslateClient.KeyNotice, manager.MissingCredentialNotice());
        manager.Configure(microsoft, "", new MicrosoftTranslateCredential { Key = "k", Region = "eastasia" });
        Assert.Equal("", manager.MissingCredentialNotice());

        var xfyun = new AppSettings
        {
            TranslateEngine = TranslateEngine.LocalOcr,
            TranslateTextProvider = TranslateTextProvider.Xfyun,
        };
        manager.Configure(xfyun, "doubao-key", null, new XfyunTranslateCredential { AppId = "app", ApiKey = "key", ApiSecret = "" });
        Assert.Equal(XfyunTranslateClient.MissingCredentialNotice, manager.MissingCredentialNotice());
        manager.Configure(xfyun, "", null, new XfyunTranslateCredential { AppId = " app ", ApiKey = " key ", ApiSecret = " secret " });
        Assert.Equal("", manager.MissingCredentialNotice());

        var bing = new AppSettings
        {
            TranslateEngine = TranslateEngine.LocalOcr,
            TranslateTextProvider = TranslateTextProvider.Bing,
        };
        manager.Configure(bing, "", null, null);
        Assert.Equal("", manager.MissingCredentialNotice());

        manager.Configure(new AppSettings { TranslateEngine = TranslateEngine.LocalOcr }, "");
        Assert.Equal(MicrosoftTranslateClient.KeyNotice, manager.MissingCredentialNotice());
    }

    // ---- 等待阶段文案 ----

    [Fact]
    public void Overlay_WaitingStatusText_NamesTheActiveService()
    {
        Assert.Equal("正在本机识别文字…", TranslateOverlayForm.WaitingStatusText(TranslateWaitPhase.Recognizing, 0));
        Assert.Equal("正在本机识别文字…", TranslateOverlayForm.WaitingStatusText(TranslateWaitPhase.Recognizing, 0, MicrosoftTranslateClient.Name));
        Assert.Equal("已发送，等待豆包响应…", TranslateOverlayForm.WaitingStatusText(TranslateWaitPhase.WaitingResponse, 0));
        Assert.Equal("已发送，等待微软翻译响应…", TranslateOverlayForm.WaitingStatusText(TranslateWaitPhase.WaitingResponse, 0, MicrosoftTranslateClient.Name));
        Assert.Equal("讯飞机器翻译已响应，正在接收译文…", TranslateOverlayForm.WaitingStatusText(TranslateWaitPhase.Receiving, 0, XfyunTranslateClient.Name));
        Assert.Equal("讯飞机器翻译已响应，正在接收译文（已收到 12 字）…", TranslateOverlayForm.WaitingStatusText(TranslateWaitPhase.Receiving, 12, XfyunTranslateClient.Name));
        Assert.Equal("微软翻译已响应，正在接收译文（已收到 9 字）…", TranslateOverlayForm.WaitingStatusText(TranslateWaitPhase.Receiving, 9, MicrosoftTranslateClient.Name));
        Assert.Null(TranslateOverlayForm.WaitingStatusText(TranslateWaitPhase.None, 0));
    }

    [Fact]
    public void Overlay_WaitingStatusFlow_UsesTheServiceFromProgress()
    {
        RunSta(() =>
        {
            using var crop = WhiteCrop(360, 200);
            using var form = new TranslateOverlayForm(crop, new Rectangle(0, 0, 360, 200), [], 10, waiting: true, ownsCrop: true);

            form.SetWaitingProgress(new TranslateWaitProgress(TranslateWaitPhase.Recognizing, 0));
            Thread.Sleep(TranslateOverlayForm.WaitingStatusDelayMs + 60);
            DrawForm(form, 360, 200);
            Assert.Equal("正在本机识别文字…", FormFieldObject(form, "_waitingStatusText"));

            form.SetWaitingProgress(new TranslateWaitProgress(TranslateWaitPhase.WaitingResponse, 0, MicrosoftTranslateClient.Name));
            Thread.Sleep(TranslateOverlayForm.WaitingStatusDelayMs + 60);
            DrawForm(form, 360, 200);
            Assert.Equal("已发送，等待微软翻译响应…", FormFieldObject(form, "_waitingStatusText"));

            form.SetWaitingProgress(new TranslateWaitProgress(TranslateWaitPhase.Receiving, 9, XfyunTranslateClient.Name));
            Thread.Sleep(TranslateOverlayForm.WaitingStatusDelayMs + 60);
            DrawForm(form, 360, 200);
            Assert.Equal("讯飞机器翻译已响应，正在接收译文（已收到 9 字）…", FormFieldObject(form, "_waitingStatusText"));
        });
    }

    // ---- 本机 OCR（真跑一次模型） ----

    [Fact]
    public void LocalOcr_RecognizesRenderedChineseAndFindsNothingOnBlank()
    {
        RunSta(() =>
        {
            var fontName = FindCjkFont();
            if (fontName is null)
            {
                return;
            }

            using var bitmap = new Bitmap(640, 140, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.White);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using var font = new Font(fontName, 44f, FontStyle.Regular, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(Color.FromArgb(20, 20, 20));
                g.DrawString("本机识别测试", font, brush, 40, 36);
            }

            var text = LocalOcrEngine.RecognizeAsync(bitmap, CancellationToken.None).GetAwaiter().GetResult();
            var compact = text.Replace(" ", "").Replace("\n", "");
            var hits = "本机识别测试".Count(c => compact.Contains(c));
            Assert.True(hits >= 4, $"OCR should read the rendered sample, hits={hits}, text={text}");

            using var blank = new Bitmap(120, 40, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(blank))
            {
                g.Clear(Color.White);
            }

            var blankText = LocalOcrEngine.RecognizeAsync(blank, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal("", blankText);
        });
    }

    // ---- 小工具 ----

    private static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    private static string XfyunReply(int code, string message, string? encodedText)
    {
        var result = encodedText is null ? "" : ",\"payload\":{\"result\":{\"text\":\"" + encodedText + "\"}}";
        return "{\"header\":{\"code\":" + code + ",\"message\":\"" + message + "\",\"sid\":\"sid-1\"}" + result + "}";
    }

    private static string? FindCjkFont()
    {
        using var fonts = new InstalledFontCollection();
        var names = fonts.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimSun", "SimHei" })
        {
            if (names.Contains(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static Bitmap WhiteCrop(int width, int height)
    {
        var crop = new Bitmap(width, height);
        using var g = Graphics.FromImage(crop);
        g.Clear(Color.White);
        return crop;
    }

    private static void DrawForm(TranslateOverlayForm form, int width, int height)
    {
        using var frame = new Bitmap(width, height);
        form.DrawToBitmap(frame, new Rectangle(0, 0, width, height));
    }

    private static object? FormFieldObject(TranslateOverlayForm form, string name) =>
        typeof(TranslateOverlayForm)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(form);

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
        Path.Combine(Path.GetTempPath(), $"bobime-translate-engine-{Guid.NewGuid():N}{extension}");
}
