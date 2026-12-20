using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace BobIme.Shell.Translate;

/// <summary>
/// 微软翻译（Azure AI Translator）v3 文本翻译：POST /translate?api-version=3.0&amp;to=…，不传 from 让服务端自动识别源语言。
/// 单次最多 2 万字符，长了按行切块逐块翻再拼回去；单块超时 30 秒。
/// 日志只记场景、字数、HTTP 状态、耗时和响应摘录，不记密钥和请求头。
/// </summary>
internal static class MicrosoftTranslateClient
{
    public const string Name = "微软翻译";
    public const string Host = "api.cognitive.microsofttranslator.com";
    public const int MaxChunkChars = 20000;
    public const string KeyNotice = "还没填微软翻译的密钥（Key）：托盘右键 → 设置… →「翻译」页填写";
    public const string RegionNotice = "还没填微软翻译的资源区域（如 eastasia）：托盘右键 → 设置… →「翻译」页填写";
    private const int TimeoutSeconds = 30;
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly JsonSerializerOptions RequestJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string MissingCredentialNotice(MicrosoftTranslateCredential credential) =>
        credential.Key.Length == 0 ? KeyNotice : credential.Region.Length == 0 ? RegionNotice : "";

    /// <summary>把本应用的语言代码换成 Azure Translator 的 to 代码；auto 和认不出来的代码返回 null。</summary>
    public static string? MapLanguage(string? code)
    {
        var normalized = TranslateProtocol.NormalizeTarget(code);
        if (normalized == TranslateProtocol.AutoTarget)
        {
            return null;
        }

        return normalized switch
        {
            "zh" => "zh-Hans",
            "tl" => "fil",
            _ => normalized,
        };
    }

    public static string BuildUrl(string toCode) =>
        $"https://{Host}/translate?api-version=3.0&to={Uri.EscapeDataString(toCode)}";

    public static string BuildBody(string text) =>
        JsonSerializer.Serialize(new[] { new Dictionary<string, string> { ["Text"] = text } }, RequestJson);

    /// <summary>解析 /translate 的回复：取第一段译文；带 error 对象或结构不对都折成 <see cref="TranslateException"/>。</summary>
    public static string ParseResponse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new TranslateException("", "微软翻译返回了看不懂的响应");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                var code = Int(error, "code").ToString(CultureInfo.InvariantCulture);
                var message = Str(error, "message").Trim();
                throw new TranslateException(code, message.Length is > 0 and <= 160 ? $"微软翻译失败（{message}）" : "微软翻译失败");
            }

            if (root.ValueKind != JsonValueKind.Array)
            {
                throw new TranslateException("", "微软翻译返回了看不懂的响应");
            }

            foreach (var item in root.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("translations", out var translations)
                    || translations.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var translation in translations.EnumerateArray())
                {
                    if (translation.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var text = Str(translation, "text").Trim();
                    if (text.Length > 0)
                    {
                        return text;
                    }
                }

                throw new TranslateException("", "微软翻译返回了空结果");
            }

            throw new TranslateException("", "微软翻译返回了看不懂的响应");
        }
    }

    /// <summary>从错误响应体里抠出 error.message，抠不到返回空串。</summary>
    public static string ParseErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object)
            {
                return Str(error, "message").Trim();
            }
        }
        catch (JsonException)
        {
        }

        return "";
    }

    public static string DescribeHttpError(int status, string? detail = null)
    {
        var hint = detail?.Trim() ?? "";
        return status switch
        {
            400 => hint.Length is > 0 and <= 160 ? $"微软翻译请求被拒绝（HTTP 400）：{hint}" : "微软翻译请求被拒绝（HTTP 400）",
            401 => "微软翻译拒绝了密钥：Key 不对、已失效，或者区域填错了，请检查设置里的 Key 和区域",
            403 => "微软翻译拒绝了请求：可能是区域填错、资源被停用，或者免费额度用完了",
            429 => "微软翻译请求太频繁或额度用完了，请稍后再试",
            >= 500 => $"微软翻译服务繁忙（HTTP {status}），请稍后再试",
            _ => $"微软翻译请求失败（HTTP {status}）",
        };
    }

    /// <summary>翻译一段文字：按语言代码定目标语言，长得超过单次上限时切块逐块翻，再把结果拼起来。</summary>
    public static async Task<TranslateOutcome> TranslateTextAsync(
        string text,
        string target,
        MicrosoftTranslateCredential credential,
        string scene,
        CancellationToken ct,
        IProgress<string>? progress = null,
        Action<TranslateWaitProgress>? wait = null)
    {
        var clean = (credential ?? MicrosoftTranslateCredential.Empty).Clean();
        var missing = MissingCredentialNotice(clean);
        if (missing.Length > 0)
        {
            throw new TranslateException("", missing);
        }

        var targetLanguage = TranslateProtocol.ResolveTextTarget(target, text);
        var toCode = MapLanguage(targetLanguage)
            ?? throw new TranslateException("", $"微软翻译不支持译成{TranslateProtocol.DisplayName(targetLanguage)}");
        var (parts, joiner) = TranslateChunks.Split(text, MaxChunkChars);
        wait?.Invoke(new TranslateWaitProgress(TranslateWaitPhase.WaitingResponse, 0, Name));
        var watch = Stopwatch.StartNew();
        var translated = new StringBuilder();
        for (var i = 0; i < parts.Length; i++)
        {
            var one = await SendChunkAsync(parts[i], toCode, clean, scene, i + 1, parts.Length, ct).ConfigureAwait(false);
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
            TranslateLog.Write($"翻译失败[{scene}]：微软翻译返回了空结果");
            throw new TranslateException("", "微软翻译返回了空结果");
        }

        TranslateLog.Write($"翻译完成[{scene}]：微软翻译 target={targetLanguage}，{text.Length} 字 → {full.Length} 字，共 {parts.Length} 段，{watch.ElapsedMilliseconds} ms");
        return new TranslateOutcome(full, targetLanguage);
    }

    private static async Task<string> SendChunkAsync(
        string chunk,
        string toCode,
        MicrosoftTranslateCredential credential,
        string scene,
        int index,
        int total,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BuildUrl(toCode))
        {
            Content = new StringContent(BuildBody(chunk), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", credential.Key);
        request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Region", credential.Region);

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
                var error = DescribeHttpError(status, ParseErrorMessage(body));
                TranslateLog.Write($"翻译失败[{scene}]：微软翻译 HTTP {status}（第 {index}/{total} 段，{chunk.Length} 字，{watch.ElapsedMilliseconds} ms），响应 {TranslateLog.Clip(body, 120)}");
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
            TranslateLog.Write($"翻译失败[{scene}]：微软翻译请求超时（第 {index}/{total} 段，{watch.ElapsedMilliseconds} ms）");
            throw new TranslateException("", "微软翻译请求超时了，请检查网络后再试");
        }
        catch (HttpRequestException ex)
        {
            TranslateLog.Write($"翻译失败[{scene}]：微软翻译连不上服务（{ex.Message}）");
            throw new TranslateException("", "连不上微软翻译服务，请检查网络后再试");
        }
        catch (IOException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (IOException ex)
        {
            TranslateLog.Write($"翻译失败[{scene}]：微软翻译连接中断（{ex.Message}）");
            throw new TranslateException("", "翻译请求中断了，请检查网络后再试");
        }
    }

    private static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : "";

    private static int Int(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var value) ? value : 0;
}
