using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BobIme.Shell.Translate;

/// <summary>
/// 必应网页翻译（免 Key）：用必应翻译网页自己调用的 ttranslatev3 接口，不需要任何凭据。
/// 先 GET https://www.bing.com/translator 拿 cookie 并从页面里抠出 params_AbusePreventionHelper 的 key/token（有效期约 1 小时）和 IG，
/// 再带 cookie 和 Origin/Referer 表单 POST /ttranslatev3?isVertical=1&amp;&amp;IG=…&amp;IID=translator.5028。
/// 这是网页自己的内部接口，不是公开 API：会话缓存在内存里，401 时重新打开页面取一次 token 再试一次。
/// 单次按 4500 字符切块；单块超时 30 秒。日志只记场景、字数、HTTP 状态、耗时和响应摘录，不记 token、IG 和 cookie。
/// </summary>
internal static class BingWebTranslateClient
{
    public const string Name = "必应网页翻译";
    public const string Host = "www.bing.com";
    public const string PageUrl = "https://www.bing.com/translator";
    public const string OriginUrl = "https://www.bing.com";
    public const string Iid = "translator.5028";
    public const int MaxChunkChars = 4500;
    private const int TimeoutSeconds = 30;
    private const string UnavailableHint = "请改用微软翻译或讯飞机器翻译";
    private const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly HttpClient Http = CreateHttp();
    private static readonly SemaphoreSlim SessionGate = new(1, 1);
    private static BingSession? _session;

    private static readonly Regex AbuseHelperPattern = new(
        @"params_AbusePreventionHelper\s*=\s*\[\s*(\d+)\s*,\s*""([^""]+)""\s*,\s*(\d+)\s*\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex IgPattern = new(
        @"\bIG\s*:\s*""([0-9A-Fa-f]+)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static HttpClient CreateHttp()
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            UseCookies = true,
            AutomaticDecompression = DecompressionMethods.All,
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.6");
        return client;
    }

    /// <summary>把本应用的语言代码换成必应的 to 代码（和微软翻译一样：zh→zh-Hans、tl→fil，其余原样）；auto 和认不出来的返回 null。</summary>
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

    /// <summary>从必应翻译页的 HTML 里抠出 key、token 和 IG，并算出会话过期时刻（token 有效期减 60 秒缓冲）。</summary>
    public static BingSession ParsePage(string html, DateTimeOffset now)
    {
        var token = AbuseHelperPattern.Match(html);
        var ig = IgPattern.Match(html);
        if (!token.Success || !ig.Success)
        {
            throw new TranslateException("", $"必应网页翻译暂时不可用（必应翻译页改版了），{UnavailableHint}");
        }

        var key = token.Groups[1].Value;
        var value = token.Groups[2].Value;
        var ttlMs = long.TryParse(token.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        var expires = now.AddMilliseconds(ttlMs > 120_000 ? ttlMs - 60_000 : Math.Max(ttlMs, 0));
        return new BingSession(value, key, ig.Groups[1].Value, expires);
    }

    public static string BuildTranslateUrl(string ig) =>
        $"https://{Host}/ttranslatev3?isVertical=1&&IG={Uri.EscapeDataString(ig)}&IID={Iid}";

    public static IReadOnlyList<KeyValuePair<string, string>> BuildFields(string text, string toCode, BingSession session) =>
    [
        new("fromLang", "auto-detect"),
        new("text", text),
        new("to", toCode),
        new("token", session.Token),
        new("key", session.Key),
    ];

    /// <summary>解析 ttranslatev3 的回复：数组里取第一段非空译文；带 statusCode 或 ShowCaptcha 的对象和坏结构都折成 <see cref="TranslateException"/>。</summary>
    public static string ParseResponse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new TranslateException("", "必应网页翻译返回了看不懂的响应");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("statusCode", out var statusElement)
                    && statusElement.ValueKind == JsonValueKind.Number
                    && statusElement.TryGetInt32(out var status))
                {
                    var detail = Str(root, "errorMessage").Trim();
                    throw new TranslateException(
                        status.ToString(CultureInfo.InvariantCulture),
                        detail.Length is > 0 and <= 160 ? $"必应网页翻译请求被拒绝（{detail}）" : $"必应网页翻译请求被拒绝（状态 {status}）");
                }

                if (root.TryGetProperty("ShowCaptcha", out var captcha)
                    && captcha.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    throw new TranslateException(
                        "captcha",
                        captcha.GetBoolean()
                            ? "必应网页翻译要求人机验证，暂时用不了，请过一会儿再试，或改用微软翻译、讯飞机器翻译"
                            : $"必应网页翻译暂时不可用（请求被拒），{UnavailableHint}");
                }

                throw new TranslateException("", "必应网页翻译返回了看不懂的响应");
            }

            if (root.ValueKind != JsonValueKind.Array)
            {
                throw new TranslateException("", "必应网页翻译返回了看不懂的响应");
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

                throw new TranslateException("", "必应网页翻译返回了空结果");
            }

            throw new TranslateException("", "必应网页翻译返回了看不懂的响应");
        }
    }

    public static string DescribeHttpError(int status) => status switch
    {
        401 or 403 => $"必应网页翻译暂时不可用（请求被拒），{UnavailableHint}",
        429 => "必应网页翻译请求太频繁了，请稍后再试，或改用微软翻译、讯飞机器翻译",
        >= 500 => $"必应网页翻译服务繁忙（HTTP {status}），请稍后再试",
        _ => $"必应网页翻译请求失败（HTTP {status}）",
    };

    /// <summary>翻译一段文字：按语言代码定目标语言，长得超过单次上限时切块逐块翻，再把结果拼起来。</summary>
    public static async Task<TranslateOutcome> TranslateTextAsync(
        string text,
        string target,
        string scene,
        CancellationToken ct,
        IProgress<string>? progress = null,
        Action<TranslateWaitProgress>? wait = null)
    {
        var targetLanguage = TranslateProtocol.ResolveTextTarget(target, text);
        var toCode = MapLanguage(targetLanguage)
            ?? throw new TranslateException("", $"必应网页翻译不支持译成{TranslateProtocol.DisplayName(targetLanguage)}");
        var (parts, joiner) = TranslateChunks.Split(text, MaxChunkChars);
        wait?.Invoke(new TranslateWaitProgress(TranslateWaitPhase.WaitingResponse, 0, Name));
        var watch = Stopwatch.StartNew();
        var translated = new StringBuilder();
        for (var i = 0; i < parts.Length; i++)
        {
            var one = await SendChunkAsync(parts[i], toCode, scene, i + 1, parts.Length, ct).ConfigureAwait(false);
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
            TranslateLog.Write($"翻译失败[{scene}]：必应网页翻译返回了空结果");
            throw new TranslateException("", "必应网页翻译返回了空结果");
        }

        TranslateLog.Write($"翻译完成[{scene}]：必应网页翻译 target={targetLanguage}，{text.Length} 字 → {full.Length} 字，共 {parts.Length} 段，{watch.ElapsedMilliseconds} ms");
        return new TranslateOutcome(full, targetLanguage);
    }

    private static async Task<BingSession> GetSessionAsync(CancellationToken ct)
    {
        var cached = Volatile.Read(ref _session);
        if (cached is not null && DateTimeOffset.UtcNow < cached.ExpiresAt)
        {
            return cached;
        }

        await SessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            cached = _session;
            if (cached is not null && DateTimeOffset.UtcNow < cached.ExpiresAt)
            {
                return cached;
            }

            var fresh = await FetchSessionAsync(ct).ConfigureAwait(false);
            Volatile.Write(ref _session, fresh);
            return fresh;
        }
        finally
        {
            SessionGate.Release();
        }
    }

    private static void InvalidateSession(BingSession session)
    {
        if (ReferenceEquals(Interlocked.CompareExchange(ref _session, null, session), session))
        {
            TranslateLog.Write("必应网页翻译：会话已作废，下次请求重新打开必应翻译页");
        }
    }

    private static async Task<BingSession> FetchSessionAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, PageUrl);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        var token = timeoutCts.Token;
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var html = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            if (status is < 200 or >= 300)
            {
                TranslateLog.Write($"必应网页翻译：打开必应翻译页失败 HTTP {status}（{watch.ElapsedMilliseconds} ms），响应 {TranslateLog.Clip(html, 120)}");
                throw new TranslateException(status.ToString(CultureInfo.InvariantCulture), $"必应网页翻译暂时不可用（打不开必应翻译页：HTTP {status}），{UnavailableHint}");
            }

            try
            {
                return ParsePage(html, DateTimeOffset.UtcNow);
            }
            catch (TranslateException ex)
            {
                TranslateLog.Write($"必应网页翻译：打开必应翻译页失败 {ex.Message}（页面 {html.Length} 字，{watch.ElapsedMilliseconds} ms）");
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            TranslateLog.Write($"必应网页翻译：打开必应翻译页超时（{watch.ElapsedMilliseconds} ms）");
            throw new TranslateException("", "必应网页翻译请求超时了，请检查网络后再试");
        }
        catch (HttpRequestException ex)
        {
            TranslateLog.Write($"必应网页翻译：连不上必应翻译页（{ex.Message}）");
            throw new TranslateException("", "连不上必应网页翻译，请检查网络后再试");
        }
        catch (IOException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (IOException ex)
        {
            TranslateLog.Write($"必应网页翻译：打开必应翻译页中断（{ex.Message}）");
            throw new TranslateException("", "翻译请求中断了，请检查网络后再试");
        }
    }

    private static async Task<string> SendChunkAsync(
        string chunk,
        string toCode,
        string scene,
        int index,
        int total,
        CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var session = await GetSessionAsync(ct).ConfigureAwait(false);
                using var request = new HttpRequestMessage(HttpMethod.Post, BuildTranslateUrl(session.Ig))
                {
                    Content = new FormUrlEncodedContent(BuildFields(chunk, toCode, session)),
                };
                request.Headers.Referrer = new Uri(PageUrl);
                request.Headers.TryAddWithoutValidation("Origin", OriginUrl);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
                var token = timeoutCts.Token;
                using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (status == 401 && attempt == 0)
                {
                    InvalidateSession(session);
                    TranslateLog.Write($"必应网页翻译：第 {index}/{total} 段的会话被拒（HTTP 401，{watch.ElapsedMilliseconds} ms），重新打开翻译页取新 token 再试一次");
                    continue;
                }

                if (status is < 200 or >= 300)
                {
                    var error = DescribeHttpError(status);
                    TranslateLog.Write($"翻译失败[{scene}]：必应网页翻译 HTTP {status}（第 {index}/{total} 段，{chunk.Length} 字，{watch.ElapsedMilliseconds} ms），响应 {TranslateLog.Clip(body, 120)}");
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
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            TranslateLog.Write($"翻译失败[{scene}]：必应网页翻译请求超时（第 {index}/{total} 段，{watch.ElapsedMilliseconds} ms）");
            throw new TranslateException("", "必应网页翻译请求超时了，请检查网络后再试");
        }
        catch (HttpRequestException ex)
        {
            TranslateLog.Write($"翻译失败[{scene}]：必应网页翻译连不上服务（{ex.Message}）");
            throw new TranslateException("", "连不上必应网页翻译，请检查网络后再试");
        }
        catch (IOException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (IOException ex)
        {
            TranslateLog.Write($"翻译失败[{scene}]：必应网页翻译连接中断（{ex.Message}）");
            throw new TranslateException("", "翻译请求中断了，请检查网络后再试");
        }
    }

    private static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : "";
}

/// <summary>必应翻译页上抠出来的会话：token、key（页面里的时间戳）和 IG，过期时刻由页面给出的有效期算。</summary>
internal sealed record BingSession(string Token, string Key, string Ig, DateTimeOffset ExpiresAt);
