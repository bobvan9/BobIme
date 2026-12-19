using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;

namespace BobIme.Shell.Translate;

/// <summary>
/// 调火山方舟（豆包）多模态大模型：截图翻译把整张截图转成 PNG data URL 连同提示词一次发过去换回文字块；
/// 翻译窗口发纯文本换回译文。超时 90 秒（真实网页实测 10–30 秒，遇到服务慢时不至于被 40 秒掐掉）；
/// 所有失败都包成 <see cref="TranslateException"/>（Message 直接给人看）。
/// 日志只记场景、尺寸/长度、token 用量、耗时、错误码、finish_reason 和响应摘录，不记 Key，也不记图片字节。
/// </summary>
internal static class DoubaoTranslateClient
{
    public const string Endpoint = "https://ark.cn-beijing.volces.com/api/v3/chat/completions";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };

    /// <summary>路线一截图翻译：整张截图一次请求，返回模型给出的文字块（可能为空表，由调用方决定怎么提示）。</summary>
    public static async Task<IReadOnlyList<TranslateBlock>> TranslateScreenshotAsync(Bitmap crop, string target, string apiKey, CancellationToken ct)
    {
        const string scene = "截图翻译";
        var prompt = TranslateProtocol.BuildScreenshotPrompt(target);
        var png = EncodePng(crop);
        var dataUrl = "data:image/png;base64," + Convert.ToBase64String(png);
        var body = TranslateProtocol.BuildVisionRequestJson(prompt, dataUrl);
        var (reply, elapsed) = await PostAsync(scene, body, apiKey, ct).ConfigureAwait(false);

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
            TranslateLog.Write($"截图翻译返回：{size}，0 块，{tokens}{FinishNote(reply)}，{elapsed} ms");
            throw new TranslateException("", "没有识别到需要翻译的文字，请重新框选一块带文字的区域。");
        }

        TranslateLog.Write($"截图翻译成功：{size}，{blocks.Count} 块，{tokens}{FinishNote(reply)}，{elapsed} ms");
        return blocks;
    }

    private static string FinishNote(ChatReply reply) =>
        reply.FinishReason is "" or "stop" ? "" : $"，finish={reply.FinishReason}";

    /// <summary>翻译窗口：纯文本翻译，自动目标按文字像不像中文现场决定。</summary>
    /// <param name="scene">日志里的场景名（翻译窗口）。</param>
    public static async Task<TranslateOutcome> TranslateTextAsync(string text, string target, string apiKey, string scene, CancellationToken ct)
    {
        var targetLanguage = TranslateProtocol.ResolveTextTarget(target, text);
        var body = TranslateProtocol.BuildTextRequestJson(TranslateProtocol.BuildTextSystemPrompt(targetLanguage), text);
        var (reply, elapsed) = await PostAsync(scene, body, apiKey, ct).ConfigureAwait(false);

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

        TranslateLog.Write($"翻译成功[{scene}]：target={targetLanguage}，{text.Length} 字 → {translation.Length} 字，tokens in {reply.PromptTokens} / out {reply.CompletionTokens}，{elapsed} ms");
        return new TranslateOutcome(translation, targetLanguage);
    }

    private static async Task<(ChatReply Reply, long ElapsedMs)> PostAsync(string scene, string body, string apiKey, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);

        var watch = Stopwatch.StartNew();
        int status;
        string responseBody;
        try
        {
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            status = (int)response.StatusCode;
            responseBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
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

        return (reply, elapsed);
    }

    private static byte[] EncodePng(Bitmap crop)
    {
        using var stream = new MemoryStream();
        crop.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
