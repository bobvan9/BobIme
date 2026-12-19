using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;

namespace BobIme.Shell.Translate;

/// <summary>截图翻译等待阶段：已发出请求等响应，或已收到响应并累计了模型输出的字符数。</summary>
internal enum TranslateWaitPhase
{
    None = 0,
    WaitingResponse = 1,
    Receiving = 2,
}

internal readonly record struct TranslateWaitProgress(TranslateWaitPhase Phase, int ReceivedChars);

/// <summary>
/// 路线一截图翻译把整张截图转成 PNG data URL 连同提示词发给模型，等整段回复收完再解析文字块（不逐行回调界面）；
/// 翻译窗口发纯文本，把译文增量通过 <see cref="IProgress{T}"/> 报出去。
/// 超时 90 秒（覆盖整个流式响应，遇到服务慢时不至于被 40 秒掐掉）；所有失败都包成 <see cref="TranslateException"/>（Message 直接给人看）。
/// 服务端如果忽略 stream 直接回整包 JSON，也能按非流式解析兜底。
/// 日志只记场景、尺寸/长度、token 用量、耗时、首字耗时、错误码、finish_reason 和响应摘录，不记 Key，也不记图片字节。
/// </summary>
internal static class DoubaoTranslateClient
{
    public const string Endpoint = "https://ark.cn-beijing.volces.com/api/v3/chat/completions";
    private const int TimeoutSeconds = 90;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(TimeoutSeconds) };

    /// <summary>
    /// 路线一截图翻译：整张截图一次请求，返回模型给出的文字块（可能为空表，由调用方决定怎么提示）。
    /// 回复仍按 SSE 流式收完（复用 <see cref="StreamAsync"/> 的吞吐与使用量统计），但不向外回调半截结果；
    /// 等待阶段经 <paramref name="progress"/> 汇报（先「等响应」，收到正文后按累计字符数报「接收中」），界面自己决定哪些值得显示。
    /// </summary>
    public static async Task<IReadOnlyList<TranslateBlock>> TranslateScreenshotAsync(
        Bitmap crop,
        string target,
        string apiKey,
        CancellationToken ct,
        Action<TranslateWaitProgress>? progress = null)
    {
        const string scene = "截图翻译";
        var prompt = TranslateProtocol.BuildScreenshotPrompt(target);
        var png = EncodePng(crop);
        var dataUrl = "data:image/png;base64," + Convert.ToBase64String(png);
        var body = TranslateProtocol.BuildVisionRequestJson(prompt, dataUrl);

        progress?.Invoke(new TranslateWaitProgress(TranslateWaitPhase.WaitingResponse, 0));
        var received = 0;
        Action<string>? onDelta = null;
        if (progress is not null)
        {
            var report = progress;
            onDelta = delta =>
            {
                received += delta.Length;
                report(new TranslateWaitProgress(TranslateWaitPhase.Receiving, received));
            };
        }

        var (reply, elapsed, firstDeltaMs) = await StreamAsync(scene, body, apiKey, onDelta, ct).ConfigureAwait(false);

        IReadOnlyList<TranslateBlock> blocks;
        try
        {
            blocks = TranslateProtocol.ParseBlocks(reply.Content);
        }
        catch (TranslateException ex)
        {
            TranslateLog.Write($"翻译失败[{scene}]：{ex.Message}{FinishNote(reply)}，响应 {TranslateLog.Clip(reply.Content, 120)}");
            throw;
        }

        var size = $"{crop.Width}×{crop.Height}，PNG {png.Length / 1024} KB";
        var tokens = $"tokens in {reply.PromptTokens} / out {reply.CompletionTokens}";
        if (blocks.Count == 0)
        {
            TranslateLog.Write($"截图翻译返回：{size}，0 块，{tokens}{FinishNote(reply)}，{elapsed} ms{FirstNote(firstDeltaMs)}");
            throw new TranslateException("", "没有识别到需要翻译的文字，请重新框选一块带文字的区域。");
        }

        TranslateLog.Write($"截图翻译成功：{size}，{blocks.Count} 块，{tokens}{FinishNote(reply)}，{elapsed} ms{FirstNote(firstDeltaMs)}");
        return blocks;
    }

    private static string FinishNote(ChatReply reply) =>
        reply.FinishReason is "" or "stop" ? "" : $"，finish={reply.FinishReason}";

    private static string FirstNote(long firstDeltaMs) =>
        firstDeltaMs >= 0 ? $"，首字 {firstDeltaMs} ms" : "";

    /// <summary>翻译窗口：纯文本翻译，自动目标按文字像不像中文现场决定；译文增量经 <paramref name="progress"/> 报给界面。</summary>
    /// <param name="scene">日志里的场景名（翻译窗口）。</param>
    public static async Task<TranslateOutcome> TranslateTextAsync(
        string text,
        string target,
        string apiKey,
        string scene,
        CancellationToken ct,
        IProgress<string>? progress = null)
    {
        var targetLanguage = TranslateProtocol.ResolveTextTarget(target, text);
        var body = TranslateProtocol.BuildTextRequestJson(TranslateProtocol.BuildTextSystemPrompt(targetLanguage), text);
        Action<string>? onDelta = progress is null ? null : progress.Report;
        var (reply, elapsed, firstDeltaMs) = await StreamAsync(scene, body, apiKey, onDelta, ct).ConfigureAwait(false);

        string translation;
        try
        {
            translation = TranslateProtocol.ParseTranslation(reply.Content);
        }
        catch (TranslateException ex)
        {
            TranslateLog.Write($"翻译失败[{scene}]：{ex.Message}，响应 {TranslateLog.Clip(reply.Content, 120)}");
            throw;
        }

        TranslateLog.Write($"翻译成功[{scene}]：target={targetLanguage}，{text.Length} 字 → {translation.Length} 字，tokens in {reply.PromptTokens} / out {reply.CompletionTokens}，{elapsed} ms{FirstNote(firstDeltaMs)}");
        return new TranslateOutcome(translation, targetLanguage);
    }

    /// <summary>
    /// 发请求并读回复：服务端回 <c>text/event-stream</c> 就逐行读 SSE 的 data 事件，累积正文并回调每个增量；
    /// 忽略 stream 直接回整包 JSON（或非 2xx 错误）时按普通响应解析，成功则把整段正文作为一次增量回调。
    /// </summary>
    private static async Task<(ChatReply Reply, long ElapsedMs, long FirstDeltaMs)> StreamAsync(
        string scene,
        string body,
        string apiKey,
        Action<string>? onDelta,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        var token = timeoutCts.Token;
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            var isEventStream = string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase);
            if (status is < 200 or >= 300 || !isEventStream)
            {
                var responseBody = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                var elapsed = watch.ElapsedMilliseconds;
                var trimmed = responseBody.Trim();
                if (trimmed.Length == 0)
                {
                    TranslateLog.Write($"翻译失败[{scene}]：HTTP {status}，响应为空");
                    throw new TranslateException("", TranslateErrors.DescribeHttpStatus(status));
                }

                ChatReply reply;
                try
                {
                    reply = TranslateProtocol.ParseChatResponse(trimmed);
                }
                catch (TranslateException ex)
                {
                    var error = ex.Code.Length == 0 && status is < 200 or >= 300
                        ? new TranslateException("", TranslateErrors.DescribeHttpStatus(status))
                        : ex;
                    TranslateLog.Write($"翻译失败[{scene}]：HTTP {status}，code={error.Code}，响应 {TranslateLog.Clip(trimmed, 120)}");
                    throw error;
                }

                if (status is < 200 or >= 300)
                {
                    TranslateLog.Write($"翻译失败[{scene}]：HTTP {status}，响应 {TranslateLog.Clip(trimmed, 120)}");
                    throw new TranslateException("", TranslateErrors.DescribeHttpStatus(status));
                }

                onDelta?.Invoke(reply.Content);
                return (reply, elapsed, elapsed);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var content = new StringBuilder();
            var promptTokens = 0;
            var completionTokens = 0;
            var finishReason = "";
            var firstDeltaMs = -1L;
            while (true)
            {
                var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (line.Length == 0 || line[0] == ':')
                {
                    continue;
                }

                if (!line.StartsWith("data:", StringComparison.Ordinal))
                {
                    continue;
                }

                var payload = line[5..].Trim();
                if (payload.Length == 0)
                {
                    continue;
                }

                if (payload == "[DONE]")
                {
                    break;
                }

                StreamDelta chunk;
                try
                {
                    chunk = TranslateProtocol.ParseStreamDelta(payload);
                }
                catch (TranslateException ex)
                {
                    TranslateLog.Write($"翻译失败[{scene}]：code={ex.Code}，流事件 {TranslateLog.Clip(payload, 120)}");
                    throw;
                }

                if (chunk.PromptTokens > 0)
                {
                    promptTokens = chunk.PromptTokens;
                }

                if (chunk.CompletionTokens > 0)
                {
                    completionTokens = chunk.CompletionTokens;
                }

                if (chunk.FinishReason.Length > 0)
                {
                    finishReason = chunk.FinishReason;
                }

                if (chunk.Content.Length > 0)
                {
                    if (firstDeltaMs < 0)
                    {
                        firstDeltaMs = watch.ElapsedMilliseconds;
                    }

                    content.Append(chunk.Content);
                    onDelta?.Invoke(chunk.Content);
                }
            }

            var totalMs = watch.ElapsedMilliseconds;
            var full = content.ToString();
            if (string.IsNullOrWhiteSpace(full))
            {
                TranslateLog.Write($"翻译失败[{scene}]：豆包翻译返回了空结果（{totalMs} ms）");
                throw new TranslateException("", "豆包翻译返回了空结果");
            }

            return (new ChatReply(full, promptTokens, completionTokens, finishReason), totalMs, firstDeltaMs);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            TranslateLog.Write($"翻译失败[{scene}]：请求超时（{watch.ElapsedMilliseconds} ms）");
            throw new TranslateException("", "翻译请求超时了，请检查网络后再试");
        }
        catch (HttpRequestException ex)
        {
            TranslateLog.Write($"翻译失败[{scene}]：连不上服务（{ex.Message}）");
            throw new TranslateException("", "连不上豆包翻译服务，请检查网络后再试");
        }
        catch (IOException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (IOException ex)
        {
            TranslateLog.Write($"翻译失败[{scene}]：连接中断（{ex.Message}）");
            throw new TranslateException("", "翻译请求中断了，请检查网络后再试");
        }
    }

    private static byte[] EncodePng(Bitmap crop)
    {
        using var stream = new MemoryStream();
        crop.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
