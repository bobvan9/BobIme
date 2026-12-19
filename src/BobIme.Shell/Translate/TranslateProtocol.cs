using System.Drawing;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace BobIme.Shell.Translate;

public sealed record TranslateLanguage(string Code, string Name);

/// <summary>翻译窗口请求的结果：译文、实际用的目标语言。</summary>
public sealed record TranslateOutcome(string Translation, string TargetLanguage);

/// <summary>方舟一次的回复：正文和 token 用量。</summary>
public sealed record ChatReply(string Content, int PromptTokens, int CompletionTokens);

/// <summary>
/// 路线一模型返回的一个文字块。坐标是 0–1000 归一化值（以图片左上角为原点）；
/// 颜色和字号是模型的估算值，可能缺。实测 doubao-seed-2-0-lite 报的 <see cref="FontSizePx"/>
/// 是按 0–1000 归一化高度来的（真实 16px 的字也报 56–62，图放大一倍数值基本不变），换算成像素时要乘图高再除以 1000。
/// </summary>
public sealed record TranslateBlock(
    int Left,
    int Top,
    int Right,
    int Bottom,
    string Text,
    string Translation,
    Color? TextColor,
    float FontSizePx,
    bool Bold,
    Color? BackgroundColor)
{
    /// <summary>按图片尺寸把归一化坐标换算成像素矩形。</summary>
    public RectangleF ToPixelRect(Size image)
    {
        var sx = image.Width / 1000f;
        var sy = image.Height / 1000f;
        return new RectangleF(Left * sx, Top * sy, (Right - Left) * sx, (Bottom - Top) * sy);
    }
}

/// <summary>翻译出错：Code 是服务端错误码（网络、解析这类本地错误为空串），Message 是直接给人看的说法。</summary>
public sealed class TranslateException : Exception
{
    public TranslateException(string code, string message) : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>翻译出错时给人看的说法：把方舟错误码、HTTP 状态码翻成能照着办的中文。</summary>
public static class TranslateErrors
{
    public static string Describe(string? code, string? detail = null)
    {
        detail = detail?.Trim();
        var probe = $"{code} {detail}";
        if (Contains(probe, "not granted") || Contains(probe, "not activated") || Contains(probe, "modelnotopen")
            || Contains(probe, "notfound") || Contains(probe, "does not exist") || Contains(probe, "not found"))
        {
            return $"这个 API Key 没有开通豆包模型（{TranslateProtocol.VisionModel}）：请先在火山方舟控制台开通该模型，或换一个已开通的 Key";
        }

        if (Contains(probe, "ratelimit") || Contains(probe, "rate limit") || Contains(probe, "quota") || Contains(probe, "too many requests"))
        {
            return "豆包请求太频繁或额度用完了，请稍后再试";
        }

        if (Contains(probe, "authentication") || Contains(probe, "invalid api key") || Contains(probe, "unauthorized")
            || Contains(probe, "api key") || Contains(probe, "accessdenied"))
        {
            return "火山方舟拒绝了 API Key：Key 不对或已失效，请检查设置里填的 Key";
        }

        return detail is { Length: > 0 and <= 160 } ? $"豆包翻译失败（{detail}）" : "豆包翻译失败";
    }

    public static string DescribeHttpStatus(int statusCode) => statusCode switch
    {
        401 or 403 => "火山方舟拒绝了 API Key：Key 不对、已失效，或者这个 Key 没有开通模型权限",
        404 => $"方舟找不到这个模型：请确认已开通 {TranslateProtocol.VisionModel}",
        429 => "豆包请求太频繁或额度用完了，请稍后再试",
        >= 500 => $"豆包服务繁忙（HTTP {statusCode}），请稍后再试",
        _ => $"豆包请求失败（HTTP {statusCode}）",
    };

    private static bool Contains(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 火山方舟（豆包）多模态大模型的协议：语言表、提示词、请求体、响应解析。
/// 路线一：截图整张发给 <c>doubao-seed-2-0-lite-260428</c>（文本 + 图片输入），提示词要求只输出 JSON，
/// 每个文字块带 0–1000 归一化坐标、原文、译文、文字颜色、估算字号、是否粗体、背景主色；
/// 翻译窗口用同一个模型做纯文本翻译（只输出译文）。两路都关掉思考模式（thinking disabled），
/// 截图那路再要 json_object，省时省钱、输出也干净。
/// </summary>
public static class TranslateProtocol
{
    public const string AutoTarget = "auto";
    public const string VisionModel = "doubao-seed-2-0-lite-260428";
    public const string TextModel = "doubao-seed-2-0-lite-260428";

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

    /// <summary>翻译窗口的自动目标：像中文就译成英文，其他一律译成简体中文。</summary>
    public static string ResolveTextTarget(string? target, string text)
    {
        var normalized = NormalizeTarget(target);
        if (normalized != AutoTarget)
        {
            return normalized;
        }

        return LooksChinese(text) ? "en" : "zh";
    }

    /// <summary>像中文：有汉字，且没有假名、谚文（日文、韩文里也有汉字，不能只看汉字）。</summary>
    public static bool LooksChinese(string? text) =>
        !string.IsNullOrEmpty(text) && text.Any(IsHan) && !text.Any(IsKana) && !text.Any(IsHangul);

    /// <summary>截图翻译的提示词（路线一骨架）：只输出 JSON 文字块，box 用 0–1000 归一化坐标。</summary>
    public static string BuildScreenshotPrompt(string? target)
    {
        var normalized = NormalizeTarget(target);
        var phrase = normalized == AutoTarget
            ? "如果原文主要是中文就翻译成英文，否则翻译成简体中文"
            : $"翻译成{DisplayName(normalized)}";
        return "识别图片中所有需要翻译的文字块，" + phrase + "。\n"
            + "只输出 JSON，不要解释。格式：\n"
            + "{\"blocks\":[{\"box\":[l,t,r,b],\"text\":\"原文\",\"translation\":\"译文\",\"color\":\"#RRGGBB\",\"font_size_px\":整数,\"bold\":true/false,\"bg_color\":\"#RRGGBB\"}]}\n"
            + "box 使用 0-1000 的归一化坐标，以图片左上角为原点。\n"
            + "同一行文字必须是一个块，不要合并不同行；装饰性数字、图标内文字可跳过；已经是目标语言的文字块不要输出。\n";
    }

    /// <summary>翻译窗口的系统提示词：只输出译文，不要解释。</summary>
    public static string BuildTextSystemPrompt(string? target)
    {
        var normalized = NormalizeTarget(target);
        var rule = normalized == AutoTarget
            ? "如果原文主要是中文就翻译成英文，否则翻译成简体中文"
            : $"把用户发来的文字翻译成{DisplayName(normalized)}";
        return $"你是翻译引擎。{rule}。只输出译文，不要解释，不要加引号或前缀。";
    }

    public static string BuildVisionRequestJson(string prompt, string imageDataUrl)
    {
        var payload = new Dictionary<string, object>
        {
            ["model"] = VisionModel,
            ["thinking"] = new Dictionary<string, object> { ["type"] = "disabled" },
            ["response_format"] = new Dictionary<string, object> { ["type"] = "json_object" },
            ["messages"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["role"] = "user",
                    ["content"] = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new Dictionary<string, object> { ["url"] = imageDataUrl },
                        },
                        new Dictionary<string, object> { ["type"] = "text", ["text"] = prompt },
                    },
                },
            },
        };
        return JsonSerializer.Serialize(payload, RequestJson);
    }

    public static string BuildTextRequestJson(string systemPrompt, string text)
    {
        var payload = new Dictionary<string, object>
        {
            ["model"] = TextModel,
            ["thinking"] = new Dictionary<string, object> { ["type"] = "disabled" },
            ["messages"] = new object[]
            {
                new Dictionary<string, object> { ["role"] = "system", ["content"] = systemPrompt },
                new Dictionary<string, object> { ["role"] = "user", ["content"] = text },
            },
        };
        return JsonSerializer.Serialize(payload, RequestJson);
    }

    /// <summary>解析方舟 /chat/completions 的回复信封：错误对象折成 <see cref="TranslateException"/>，成功取 choices[0].message.content 和 usage。</summary>
    public static ChatReply ParseChatResponse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new TranslateException("", "豆包翻译返回了看不懂的响应");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new TranslateException("", "豆包翻译返回了看不懂的响应");
            }

            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                var code = Str(error, "code");
                var message = Str(error, "message");
                throw new TranslateException(code, TranslateErrors.Describe(code, message));
            }

            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0
                || choices[0].ValueKind != JsonValueKind.Object
                || !choices[0].TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
            {
                throw new TranslateException("", "豆包翻译返回了看不懂的响应");
            }

            var content = Str(msg, "content");
            if (string.IsNullOrWhiteSpace(content))
            {
                throw new TranslateException("", "豆包翻译返回了空结果");
            }

            var promptTokens = 0;
            var completionTokens = 0;
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                promptTokens = Int(usage, "prompt_tokens");
                completionTokens = Int(usage, "completion_tokens");
            }

            return new ChatReply(content, promptTokens, completionTokens);
        }
    }

    /// <summary>翻译窗口的回复正文：去空白，空的就是空结果。</summary>
    public static string ParseTranslation(string content)
    {
        var text = content.Trim();
        if (text.Length == 0)
        {
            throw new TranslateException("", "豆包翻译返回了空结果");
        }

        return text;
    }

    /// <summary>
    /// 解析路线一模型输出的 JSON（容忍 ```json 围栏和前后闲话）：<c>{"blocks":[...]}</c> 或直接一个数组。
    /// 每块校验 box（4 个数字、宽高为正，夹到 0–1000）、text/translation 非空；颜色解析不了就留空；坏块跳过不报错。
    /// 一个 JSON 都抠不出来、或没有 blocks 数组时才抛 <see cref="TranslateException"/>；<c>{"blocks":[]}</c> 正常返回空表。
    /// </summary>
    public static IReadOnlyList<TranslateBlock> ParseBlocks(string content)
    {
        var json = ExtractJson(content);
        if (json is null)
        {
            throw new TranslateException("", "豆包翻译返回了看不懂的响应");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new TranslateException("", "豆包翻译返回了看不懂的响应");
        }

        using (doc)
        {
            var root = doc.RootElement;
            JsonElement array;
            if (root.ValueKind == JsonValueKind.Array)
            {
                array = root;
            }
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("blocks", out var blocks) && blocks.ValueKind == JsonValueKind.Array)
            {
                array = blocks;
            }
            else
            {
                throw new TranslateException("", "豆包翻译返回了看不懂的响应");
            }

            var result = new List<TranslateBlock>();
            foreach (var item in array.EnumerateArray())
            {
                if (TryParseBlock(item, out var block))
                {
                    result.Add(block);
                }
            }

            return result;
        }
    }

    /// <summary>解析 <c>#RRGGBB</c>（也认 <c>#RGB</c> 简写和缺 # 的写法），解析不了返回 null。</summary>
    public static Color? ParseColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var s = value.Trim();
        if (s.StartsWith('#'))
        {
            s = s[1..];
        }

        if (s.Length == 3)
        {
            s = string.Concat(s[0], s[0], s[1], s[1], s[2], s[2]);
        }

        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            return null;
        }

        return Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    }

    private static bool TryParseBlock(JsonElement item, out TranslateBlock block)
    {
        block = null!;
        if (item.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!item.TryGetProperty("box", out var box) || box.ValueKind != JsonValueKind.Array || box.GetArrayLength() != 4)
        {
            return false;
        }

        var nums = new double[4];
        var index = 0;
        foreach (var n in box.EnumerateArray())
        {
            if (n.ValueKind != JsonValueKind.Number || !n.TryGetDouble(out nums[index]))
            {
                return false;
            }

            index++;
        }

        if (nums[2] <= nums[0] || nums[3] <= nums[1])
        {
            return false;
        }

        var left = (int)Math.Round(Math.Clamp(nums[0], 0, 1000));
        var top = (int)Math.Round(Math.Clamp(nums[1], 0, 1000));
        var right = (int)Math.Round(Math.Clamp(nums[2], 0, 1000));
        var bottom = (int)Math.Round(Math.Clamp(nums[3], 0, 1000));
        if (right <= left || bottom <= top)
        {
            return false;
        }

        var text = Str(item, "text").Trim();
        var translation = Str(item, "translation").Trim();
        if (text.Length == 0 || translation.Length == 0)
        {
            return false;
        }

        var fontSize = item.TryGetProperty("font_size_px", out var f) && f.ValueKind == JsonValueKind.Number && f.TryGetSingle(out var fv) ? fv : 0f;
        if (float.IsNaN(fontSize) || float.IsInfinity(fontSize) || fontSize < 0)
        {
            fontSize = 0f;
        }

        var bold = item.TryGetProperty("bold", out var b) && b.ValueKind == JsonValueKind.True;
        var textColor = ParseColor(Str(item, "color"));
        var background = ParseColor(Str(item, "bg_color"));
        block = new TranslateBlock(left, top, right, bottom, text, translation, textColor, fontSize, bold, background);
        return true;
    }

    private static string? ExtractJson(string content)
    {
        var text = content.Trim();
        var objStart = text.IndexOf('{');
        var arrStart = text.IndexOf('[');
        int start;
        char close;
        if (objStart >= 0 && (arrStart < 0 || objStart < arrStart))
        {
            start = objStart;
            close = '}';
        }
        else if (arrStart >= 0)
        {
            start = arrStart;
            close = ']';
        }
        else
        {
            return null;
        }

        var end = text.LastIndexOf(close);
        return end > start ? text[start..(end + 1)] : null;
    }

    private static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : "";

    private static int Int(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var value) ? value : 0;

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

    private static bool IsCjk(char c) => c switch
    {
        >= '\u2E80' and <= '\u9FFF' => true,
        >= '\uAC00' and <= '\uD7AF' => true,
        >= '\uF900' and <= '\uFAFF' => true,
        >= '\uFF00' and <= '\uFFEF' => true,
        _ => false,
    };

    private static bool IsHan(char c) => c is (>= '\u3400' and <= '\u4DBF') or (>= '\u4E00' and <= '\u9FFF') or (>= '\uF900' and <= '\uFAFF');

    private static bool IsKana(char c) => c is (>= '\u3040' and <= '\u30FF') or (>= '\u31F0' and <= '\u31FF');

    private static bool IsHangul(char c) => c is (>= '\uAC00' and <= '\uD7AF') or (>= '\u1100' and <= '\u11FF') or (>= '\u3130' and <= '\u318F');
}
