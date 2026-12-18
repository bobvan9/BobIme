using System.Text.Encodings.Web;
using System.Text.Json;

namespace BobIme.Shell.Translate;

public sealed record TranslateLanguage(string Code, string Name);

/// <summary>服务端返回的一条译文。</summary>
public sealed record TranslateReply(string Translation, string? DetectedSourceLanguage);

/// <summary>翻译请求的结果：译文、实际用的目标语言、自动识别出的原文语言。</summary>
public sealed record TranslateOutcome(string Translation, string TargetLanguage, string? DetectedSourceLanguage);

/// <summary>翻译出错：Code 是服务端业务码（网络、解析这类本地错误为 0），Message 是直接给人看的说法。</summary>
public sealed class TranslateException : Exception
{
    public TranslateException(int code, string message) : base(message)
    {
        Code = code;
    }

    public int Code { get; }
}

/// <summary>翻译出错时给人看的说法：把业务码、HTTP 状态码翻成能照着办的中文。</summary>
public static class TranslateErrors
{
    public static string Describe(int code, string? detail = null)
    {
        detail = detail?.Trim();
        if (detail?.Contains("not granted", StringComparison.OrdinalIgnoreCase) == true
            || detail?.Contains("not activated", StringComparison.OrdinalIgnoreCase) == true)
        {
            return "这个 API Key 没有开通机器翻译服务：请先在火山引擎开通豆包机器翻译（volc.speech.mt），或换一个已开通的 Key";
        }

        var hint = code switch
        {
            45000001 => "豆包翻译说请求参数不对",
            45000130 => "文字太长了：单次最多 16 条、单条不超过 1024 个 token，请删短一点再试",
            55000001 => "豆包翻译服务内部出错，请稍后再试",
            >= 55000000 and < 56000000 => "豆包翻译服务内部出错，请稍后再试",
            _ => "豆包翻译失败",
        };
        return detail is { Length: > 0 and <= 160 } ? $"{hint}（{detail}）" : hint;
    }

    public static string DescribeHttpStatus(int statusCode) => statusCode switch
    {
        401 or 403 => "豆包翻译拒绝了 API Key：Key 不对，或者这个 Key 没有开通机器翻译服务（volc.speech.mt）",
        404 => "豆包翻译找不到这个服务：请确认已开通机器翻译大模型",
        429 => "豆包翻译请求太频繁或额度用完了，请稍后再试",
        >= 500 => $"豆包翻译服务繁忙（HTTP {statusCode}），请稍后再试",
        _ => $"豆包翻译请求失败（HTTP {statusCode}）",
    };
}

/// <summary>
/// 豆包机器翻译大模型（火山引擎 openspeech）的协议：语言表、请求体、响应解析。
/// 请求 <c>POST https://openspeech.bytedance.com/api/v3/machine_translation/matx_translate</c>，
/// 头带 <c>X-Api-Key</c>（新控制台的 API Key）、<c>X-Api-Resource-Id: volc.speech.mt</c>、<c>X-Api-Request-Id</c>；
/// 体里 <c>target_language</c> 必填，<c>source_language</c> 不填就是自动识别，<c>text_list</c> 最多 16 条、单条不超过 1024 token。
/// 响应 <c>code</c> 20000000 为成功，译文在 <c>data.translation_list[].translation</c>。
/// </summary>
public static class TranslateProtocol
{
    public const string AutoTarget = "auto";
    public const int SuccessCode = 20000000;
    public const int MaxTextCount = 16;

    /// <summary>支持的 32 种语言，按火山引擎文档的顺序。</summary>
    public static IReadOnlyList<TranslateLanguage> Languages { get; } = new TranslateLanguage[]
    {
        new("zh", "中文（简体）"),
        new("en", "英语"),
        new("ja", "日语"),
        new("ko", "韩语"),
        new("fr", "法语"),
        new("de", "德语"),
        new("es", "西班牙语"),
        new("pt", "葡萄牙语"),
        new("ru", "俄语"),
        new("ar", "阿拉伯语"),
        new("it", "意大利语"),
        new("nl", "荷兰语"),
        new("pl", "波兰语"),
        new("ro", "罗马尼亚语"),
        new("sv", "瑞典语"),
        new("da", "丹麦语"),
        new("nb", "挪威语"),
        new("fi", "芬兰语"),
        new("hu", "匈牙利语"),
        new("cs", "捷克语"),
        new("hr", "克罗地亚语"),
        new("el", "希腊语"),
        new("he", "希伯来语"),
        new("tr", "土耳其语"),
        new("uk", "乌克兰语"),
        new("th", "泰语"),
        new("vi", "越南语"),
        new("id", "印度尼西亚语"),
        new("ms", "马来语"),
        new("tl", "菲律宾语"),
        new("hi", "印地语"),
        new("zh-Hant", "中文（繁体）"),
    };

    private static readonly JsonSerializerOptions RequestJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static bool IsKnownLanguage(string? code) => FindLanguage(code) is not null;

    public static string DisplayName(string? code) => FindLanguage(code)?.Name ?? code ?? "";

    /// <summary>设置里存的翻译语言：认不出来的代码一律回落到「自动」，大小写还原成表里的写法。</summary>
    public static string NormalizeTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return AutoTarget;
        }

        var trimmed = target.Trim();
        if (trimmed.Equals(AutoTarget, StringComparison.OrdinalIgnoreCase))
        {
            return AutoTarget;
        }

        return FindLanguage(trimmed)?.Code ?? AutoTarget;
    }

    /// <summary>自动目标：像中文（有汉字、没有假名和谚文）就译成英文，其他一律译成简体中文。</summary>
    public static string ResolveTarget(string? target, string text)
    {
        var normalized = NormalizeTarget(target);
        if (normalized != AutoTarget)
        {
            return normalized;
        }

        return OcrText.LooksChinese(text) ? "en" : "zh";
    }

    public static string BuildRequestJson(string targetLanguage, IReadOnlyList<string> textList)
    {
        if (textList.Count == 0)
        {
            throw new ArgumentException("至少给一条文字", nameof(textList));
        }

        if (textList.Count > MaxTextCount)
        {
            throw new ArgumentException($"一次最多 {MaxTextCount} 条", nameof(textList));
        }

        var payload = new Dictionary<string, object>
        {
            ["target_language"] = targetLanguage,
            ["text_list"] = textList,
        };
        return JsonSerializer.Serialize(payload, RequestJson);
    }

    public static TranslateReply ParseResponse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new TranslateException(0, "豆包翻译返回了看不懂的响应");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new TranslateException(0, "豆包翻译返回了看不懂的响应");
            }

            var code = root.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.Number && codeEl.TryGetInt32(out var parsed) ? parsed : 0;
            var message = root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String ? msgEl.GetString() ?? "" : "";
            if (code != SuccessCode)
            {
                throw new TranslateException(code, TranslateErrors.Describe(code, message));
            }

            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("translation_list", out var list) || list.ValueKind != JsonValueKind.Array
                || list.GetArrayLength() == 0)
            {
                throw new TranslateException(0, "豆包翻译返回了空结果");
            }

            var first = list[0];
            if (first.ValueKind != JsonValueKind.Object)
            {
                throw new TranslateException(0, "豆包翻译返回了看不懂的响应");
            }

            var translation = (first.TryGetProperty("translation", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "").Trim();
            if (translation.Length == 0)
            {
                throw new TranslateException(0, "豆包翻译返回了空结果");
            }

            var detected = first.TryGetProperty("detected_source_language", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            if (string.IsNullOrEmpty(detected))
            {
                detected = null;
            }

            return new TranslateReply(translation, detected);
        }
    }

    private static TranslateLanguage? FindLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var trimmed = code.Trim();
        foreach (var language in Languages)
        {
            if (language.Code.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return language;
            }
        }

        return null;
    }
}
