using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace BobIme.Shell.Translate;

/// <summary>
/// 讯飞机器翻译（新）的 /v1/its 接口：HMAC-SHA256 签名放在 URL 的 query 里（authorization / host / date），
/// 请求体是 JSON，待译文字 base64 放在 payload.input_data.text，回复的译文也是 base64 套一层 JSON。
/// 它不支持自动识别源语言、只能在中文和外文之间互译、没有繁体中文；支持的语种是本表里的一部分（见 <see cref="MapLanguage"/>）。
/// 单次上限 5000 字符，这里按 4500 切块；单块超时 30 秒。
/// URL 里带着 APIKey（base64），日志和异常文本都不记 URL。
/// </summary>
internal static class XfyunTranslateClient
{
    public const string Name = "讯飞机器翻译";
    public const string Host = "itrans.xf-yun.com";
    public const string RequestPath = "/v1/its";
    public const int MaxChunkChars = 4500;
    public const string MissingCredentialNotice = "还没填齐讯飞机器翻译的 APPID、APIKey 和 APISecret：托盘右键 → 设置… →「翻译」页填写";
    private const int TimeoutSeconds = 30;
    private const string DatePattern = "ddd, dd MMM yyyy HH:mm:ss 'GMT'";
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly JsonSerializerOptions RequestJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly HashSet<string> SupportedLanguages = new(StringComparer.Ordinal)
    {
        "en", "ja", "ko", "fr", "de", "es", "ru", "ar", "nl", "pl", "ro", "sv",
        "hu", "cs", "el", "he", "tr", "uk", "th", "vi", "id", "ms", "tl", "hi",
    };

    public static string MissingCredentialNoticeFor(XfyunTranslateCredential credential) =>
        credential.AppId.Length == 0 || credential.ApiKey.Length == 0 || credential.ApiSecret.Length == 0
            ? MissingCredentialNotice
            : "";

    /// <summary>本应用的语言代码 → 讯飞的语种参数：中文是 cn，支持的外文原样；不支持的（如 pt、it、zh-Hant）返回 null。</summary>
    public static string? MapLanguage(string? code)
    {
        var normalized = TranslateProtocol.NormalizeTarget(code);
        if (normalized == TranslateProtocol.AutoTarget)
        {
            return null;
        }

        if (normalized == "zh")
        {
            return "cn";
        }

        return SupportedLanguages.Contains(normalized) ? normalized : null;
    }

    /// <summary>RFC1123 的 UTC 时间（如 <c>Thu, 18 Nov 2021 03:05:18 GMT</c>），服务端只认 ±5 分钟以内。</summary>
    public static string BuildDate(DateTime utc) =>
        utc.ToUniversalTime().ToString(DatePattern, CultureInfo.InvariantCulture);

    /// <summary>按官方规则算 authorization：signature_origin → HMAC-SHA256(apiSecret) → base64，再拼 authorization_origin → base64。</summary>
    public static string BuildAuthorization(string apiKey, string apiSecret, string date)
    {
        var origin = $"host: {Host}\ndate: {date}\nPOST {RequestPath} HTTP/1.1";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(apiSecret));
        var signature = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(origin)));
        var header = $"api_key=\"{apiKey}\", algorithm=\"hmac-sha256\", headers=\"host date request-line\", signature=\"{signature}\"";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(header));
    }

    public static string BuildUrl(string apiKey, string apiSecret, string date)
    {
        var authorization = BuildAuthorization(apiKey, apiSecret, date);
        return $"https://{Host}{RequestPath}?authorization={Uri.EscapeDataString(authorization)}&host={Uri.EscapeDataString(Host)}&date={Uri.EscapeDataString(date)}";
    }

    public static string BuildBody(string appId, string from, string to, string text)
    {
        var payload = new Dictionary<string, object>
        {
            ["header"] = new Dictionary<string, object> { ["app_id"] = appId, ["status"] = 3 },
            ["parameter"] = new Dictionary<string, object>
            {
                ["its"] = new Dictionary<string, object>
                {
                    ["from"] = from,
                    ["to"] = to,
                    ["result"] = new Dictionary<string, object>(),
                },
            },
            ["payload"] = new Dictionary<string, object>
            {
                ["input_data"] = new Dictionary<string, object>
                {
                    ["encoding"] = "utf8",
                    ["status"] = 3,
                    ["text"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)),
                },
            },
        };
        return JsonSerializer.Serialize(payload, RequestJson);
    }

    /// <summary>按文字里出现的文字猜源语种（讯飞不自动识别）：汉字→cn、假名→ja、谚文→ko、西里尔→ru/uk、阿拉伯→ar、泰→th、希伯来→he、天城文→hi、希腊→el，其余当 en。</summary>
    public static string DetectSource(string text)
    {
        var han = false;
        var kana = false;
        var hangul = false;
        var cyrillic = false;
        var ukrainian = false;
        var arabic = false;
        var thai = false;
        var hebrew = false;
        var devanagari = false;
        var greek = false;
        foreach (var c in text)
        {
            if (c is (>= '\u3400' and <= '\u4DBF') or (>= '\u4E00' and <= '\u9FFF') or (>= '\uF900' and <= '\uFAFF'))
            {
                han = true;
            }
            else if (c is (>= '\u3040' and <= '\u30FF') or (>= '\u31F0' and <= '\u31FF'))
            {
                kana = true;
            }
            else if (c is (>= '\uAC00' and <= '\uD7AF') or (>= '\u1100' and <= '\u11FF') or (>= '\u3130' and <= '\u318F'))
            {
                hangul = true;
            }
            else if (c is (>= '\u0400' and <= '\u04FF'))
            {
                cyrillic = true;
                if (c is 'і' or 'ї' or 'є' or 'ґ' or 'І' or 'Ї' or 'Є' or 'Ґ')
                {
                    ukrainian = true;
                }
            }
            else if (c is (>= '\u0600' and <= '\u06FF'))
            {
                arabic = true;
            }
            else if (c is (>= '\u0E00' and <= '\u0E7F'))
            {
                thai = true;
            }
            else if (c is (>= '\u0590' and <= '\u05FF'))
            {
                hebrew = true;
            }
            else if (c is (>= '\u0900' and <= '\u097F'))
            {
                devanagari = true;
            }
            else if (c is (>= '\u0370' and <= '\u03FF'))
            {
                greek = true;
            }
        }

        if (han && !kana && !hangul)
        {
            return "cn";
        }

        if (kana)
        {
            return "ja";
        }

        if (hangul)
        {
            return "ko";
        }

        if (cyrillic)
        {
            return ukrainian ? "uk" : "ru";
        }

        if (arabic)
        {
            return "ar";
        }

        if (thai)
        {
            return "th";
        }

        if (hebrew)
        {
            return "he";
        }

        if (devanagari)
        {
            return "hi";
        }

        if (greek)
        {
            return "el";
        }

        return "en";
    }

    public static string SourceDisplayName(string code) =>
        code == "cn" ? "简体中文" : TranslateProtocol.DisplayName(code);

    /// <summary>
    /// 定 from/to 并检查能不能译：只能是「中文↔外文」；目标不支持、原文已经是目标语言、或者外文译外文都直接抛 <see cref="TranslateException"/>。
    /// </summary>
    public static (string From, string To) ResolvePair(string targetLanguage, string text)
    {
        var to = MapLanguage(targetLanguage)
            ?? throw new TranslateException("", $"讯飞机器翻译不支持译成{TranslateProtocol.DisplayName(targetLanguage)}，请改用微软翻译，或在设置里换一种翻译语言");
        var source = DetectSource(text);
        if (to == "cn")
        {
            if (source == "cn")
            {
                throw new TranslateException("", "原文已经是简体中文，不需要翻译");
            }

            return (source, to);
        }

        if (source == "cn")
        {
            return (source, to);
        }

        if (source == to)
        {
            throw new TranslateException("", $"原文看起来已经是{TranslateProtocol.DisplayName(targetLanguage)}，不需要翻译");
        }

        throw new TranslateException("", $"讯飞机器翻译只能在中外文之间互译，不能把{SourceDisplayName(source)}译成{TranslateProtocol.DisplayName(targetLanguage)}；请改用微软翻译，或在设置里换一种翻译语言");
    }

    /// <summary>解析 /v1/its 的回复信封：header.code 非 0 报错；否则把 payload.result.text 做 base64 解码，再取 trans_result.dst。</summary>
    public static string ParseResponse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new TranslateException("", "讯飞机器翻译返回了看不懂的响应");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new TranslateException("", "讯飞机器翻译返回了看不懂的响应");
            }

            if (!root.TryGetProperty("header", out var header) || header.ValueKind != JsonValueKind.Object)
            {
                throw new TranslateException("", "讯飞机器翻译返回了看不懂的响应");
            }

            var code = Int(header, "code");
            if (code != 0)
            {
                throw new TranslateException(code.ToString(CultureInfo.InvariantCulture), DescribeHeaderError(code, Str(header, "message")));
            }

            if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object
                || !payload.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
            {
                throw new TranslateException("", "讯飞机器翻译返回了看不懂的响应");
            }

            var encoded = Str(result, "text").Trim();
            if (encoded.Length == 0)
            {
                throw new TranslateException("", "讯飞机器翻译返回了空结果");
            }

            string decoded;
            try
            {
                decoded = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            }
            catch (FormatException)
            {
                throw new TranslateException("", "讯飞机器翻译返回了看不懂的响应");
            }

            JsonDocument inner;
            try
            {
                inner = JsonDocument.Parse(decoded);
            }
            catch (JsonException)
            {
                throw new TranslateException("", "讯飞机器翻译返回了看不懂的响应");
            }

            using (inner)
            {
                if (inner.RootElement.ValueKind != JsonValueKind.Object
                    || !inner.RootElement.TryGetProperty("trans_result", out var trans) || trans.ValueKind != JsonValueKind.Object)
                {
                    throw new TranslateException("", "讯飞机器翻译返回了看不懂的响应");
                }

                var dst = Str(trans, "dst").Trim();
                if (dst.Length == 0)
                {
                    throw new TranslateException("", "讯飞机器翻译返回了空结果");
                }

                return dst;
            }
        }
    }

    /// <summary>从响应体里读讯飞的业务错误信封（<c>header.code</c> 非 0，HTTP 状态可能是 500 或 200）；不是信封或 code 为 0 返回 false。</summary>
    public static bool TryParseHeaderError(string json, out int code, out string message)
    {
        code = 0;
        message = "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("header", out var header)
                || header.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var parsed = Int(header, "code");
            if (parsed == 0)
            {
                return false;
            }

            code = parsed;
            message = Str(header, "message").Trim();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>业务错误码 → 给人看的说法：11200 是没额度/没开通（最常见的「licc failed」）。</summary>
    public static string DescribeHeaderError(int code, string? message = null)
    {
        var detail = TranslateLog.Clip(message?.Trim() ?? "", 80);
        if (code == 11200 && detail.Contains("licc", StringComparison.OrdinalIgnoreCase))
        {
            return "讯飞机器翻译没有可用授权或字符量（错误码 11200）：请确认应用已添加「机器翻译」服务，并到讯飞开放平台机器翻译产品页（www.xfyun.cn/services/xftrans）领取免费字符包（新用户 200 万字符，有效期一年）";
        }

        return detail.Length > 0 ? $"讯飞机器翻译失败（错误码 {code}：{detail}）" : $"讯飞机器翻译失败（错误码 {code}）";
    }

    /// <summary>从鉴权错误响应体（<c>{"message":"..."}</c>）里抠出 message，抠不到返回空串。</summary>
    public static string ParseMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String)
            {
                return (message.GetString() ?? "").Trim();
            }
        }
        catch (JsonException)
        {
        }

        return "";
    }

    public static string DescribeHttpError(int status, string? detail = null)
    {
        var text = detail?.Trim() ?? "";
        if (text.Contains("valid date", StringComparison.OrdinalIgnoreCase))
        {
            return "讯飞机器翻译拒绝了请求：本机时间偏差超过 5 分钟，请校准系统时间后再试";
        }

        return status switch
        {
            401 or 403 => "讯飞机器翻译鉴权失败：请检查设置里的 APPID、APIKey、APISecret 是否填对且互相配套",
            429 => "讯飞机器翻译请求太频繁或额度用完了，请稍后再试",
            >= 500 => $"讯飞机器翻译服务繁忙（HTTP {status}），请稍后再试",
            _ => text.Length is > 0 and <= 160 ? $"讯飞机器翻译请求失败（HTTP {status}）：{text}" : $"讯飞机器翻译请求失败（HTTP {status}）",
        };
    }

    /// <summary>把可能混进 URL query 的文字抹掉（authorization 里编码着 APIKey），只用于日志。</summary>
    public static string Redact(string? message)
    {
        var text = message ?? "";
        var at = text.IndexOf("authorization=", StringComparison.OrdinalIgnoreCase);
        if (at < 0)
        {
            return text;
        }

        var end = at;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != '"')
        {
            end++;
        }

        return text[..at] + "authorization=<hidden>" + text[end..];
    }

    public static async Task<TranslateOutcome> TranslateTextAsync(
        string text,
        string target,
        XfyunTranslateCredential credential,
        string scene,
        CancellationToken ct,
        IProgress<string>? progress = null,
        Action<TranslateWaitProgress>? wait = null)
    {
        var clean = (credential ?? XfyunTranslateCredential.Empty).Clean();
        var missing = MissingCredentialNoticeFor(clean);
        if (missing.Length > 0)
        {
            throw new TranslateException("", missing);
        }

        var targetLanguage = TranslateProtocol.ResolveTextTarget(target, text);
        var (from, to) = ResolvePair(targetLanguage, text);
        var (parts, joiner) = TranslateChunks.Split(text, MaxChunkChars);
        wait?.Invoke(new TranslateWaitProgress(TranslateWaitPhase.WaitingResponse, 0, Name));
        var watch = Stopwatch.StartNew();
        var translated = new StringBuilder();
        for (var i = 0; i < parts.Length; i++)
        {
            var one = await SendChunkAsync(parts[i], from, to, clean, scene, i + 1, parts.Length, ct).ConfigureAwait(false);
            var prefix = i > 0 ? joiner : "";
            translated.Append(prefix).Append(one);
            progress?.Report(prefix + one);
            if (wait is not null)
            {
                wait(new TranslateWaitProgress(TranslateWaitPhase.Receiving, translated.Length, Name));
            }
        }

        var full = translated.ToString().Trim();
        if (full.Length == 0)
        {
            TranslateLog.Write($"翻译失败[{scene}]：讯飞机器翻译返回了空结果");
            throw new TranslateException("", "讯飞机器翻译返回了空结果");
        }

        TranslateLog.Write($"翻译完成[{scene}]：讯飞机器翻译 {from}→{to}，{text.Length} 字 → {full.Length} 字，共 {parts.Length} 段，{watch.ElapsedMilliseconds} ms");
        return new TranslateOutcome(full, targetLanguage);
    }

    private static async Task<string> SendChunkAsync(
        string chunk,
        string from,
        string to,
        XfyunTranslateCredential credential,
        string scene,
        int index,
        int total,
        CancellationToken ct)
    {
        var date = BuildDate(DateTime.UtcNow);
        var url = BuildUrl(credential.ApiKey, credential.ApiSecret, date);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(BuildBody(credential.AppId, from, to, chunk), Encoding.UTF8, "application/json"),
        };
        request.Headers.Host = Host;
        request.Headers.TryAddWithoutValidation("app_id", credential.AppId);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        var token = timeoutCts.Token;
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            if (status is < 200 or >= 300)
            {
                if (TryParseHeaderError(body, out var bizCode, out var bizMessage))
                {
                    TranslateLog.Write($"翻译失败[{scene}]：讯飞机器翻译 HTTP {status}，错误码 {bizCode}（{TranslateLog.Clip(bizMessage, 80)}），第 {index}/{total} 段，{chunk.Length} 字，{watch.ElapsedMilliseconds} ms");
                    throw new TranslateException(bizCode.ToString(CultureInfo.InvariantCulture), DescribeHeaderError(bizCode, bizMessage));
                }

                var error = DescribeHttpError(status, ParseMessage(body));
                TranslateLog.Write($"翻译失败[{scene}]：讯飞机器翻译 HTTP {status}（第 {index}/{total} 段，{chunk.Length} 字，{watch.ElapsedMilliseconds} ms），响应 {TranslateLog.Clip(body, 120)}");
                throw new TranslateException(status.ToString(CultureInfo.InvariantCulture), error);
            }

            try
            {
                return ParseResponse(body);
            }
            catch (TranslateException ex)
            {
                TranslateLog.Write($"翻译失败[{scene}]：{ex.Message}（第 {index}/{total} 段，{chunk.Length} 字），响应 {TranslateLog.Clip(body, 120)}");
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            TranslateLog.Write($"翻译失败[{scene}]：讯飞机器翻译请求超时（第 {index}/{total} 段，{watch.ElapsedMilliseconds} ms）");
            throw new TranslateException("", "讯飞机器翻译请求超时了，请检查网络后再试");
        }
        catch (HttpRequestException ex)
        {
            TranslateLog.Write($"翻译失败[{scene}]：讯飞机器翻译连不上服务（{Redact(ex.Message)}）");
            throw new TranslateException("", "连不上讯飞机器翻译服务，请检查网络后再试");
        }
        catch (IOException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (IOException ex)
        {
            TranslateLog.Write($"翻译失败[{scene}]：讯飞机器翻译连接中断（{Redact(ex.Message)}）");
            throw new TranslateException("", "翻译请求中断了，请检查网络后再试");
        }
    }

    private static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : "";

    private static int Int(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var value) ? value : 0;
}
