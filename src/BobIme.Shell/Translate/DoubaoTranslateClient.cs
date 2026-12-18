using System.Diagnostics;
using System.Text;

namespace BobIme.Shell.Translate;

/// <summary>
/// 调豆包机器翻译大模型：一次发一段文字，返回译文。
/// 超时 20 秒；所有失败都包成 <see cref="TranslateException"/>（Message 直接给人看）。
/// 日志只记场景、长度、耗时、业务码和响应摘录，不记 Key。
/// </summary>
internal static class DoubaoTranslateClient
{
    public const string Endpoint = "https://openspeech.bytedance.com/api/v3/machine_translation/matx_translate";
    public const string ResourceId = "volc.speech.mt";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <param name="scene">日志里的场景名（截图翻译 / 翻译窗口）。</param>
    public static async Task<TranslateOutcome> TranslateAsync(string text, string target, string apiKey, string scene, CancellationToken ct)
    {
        var targetLanguage = TranslateProtocol.ResolveTarget(target, text);
        var body = TranslateProtocol.BuildRequestJson(targetLanguage, new[] { text });
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("X-Api-Key", apiKey);
        request.Headers.TryAddWithoutValidation("X-Api-Resource-Id", ResourceId);
        request.Headers.TryAddWithoutValidation("X-Api-Request-Id", Guid.NewGuid().ToString());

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
            throw new TranslateException(0, "翻译请求超时了，请检查网络后再试");
        }
        catch (HttpRequestException ex)
        {
            TranslateLog.Write($"翻译失败[{scene}]：连不上服务（{ex.Message}）");
            throw new TranslateException(0, "连不上豆包翻译服务，请检查网络后再试");
        }

        var trimmed = responseBody.Trim();
        if (trimmed.Length == 0)
        {
            TranslateLog.Write($"翻译失败[{scene}]：HTTP {status}，响应为空");
            throw new TranslateException(0, TranslateErrors.DescribeHttpStatus(status));
        }

        TranslateReply reply;
        try
        {
            reply = TranslateProtocol.ParseResponse(trimmed);
        }
        catch (TranslateException ex)
        {
            var error = ex.Code == 0 && status is < 200 or >= 300
                ? new TranslateException(0, TranslateErrors.DescribeHttpStatus(status))
                : ex;
            TranslateLog.Write($"翻译失败[{scene}]：HTTP {status}，code={error.Code}，响应 {FileLog.Clip(trimmed, 120)}");
            throw error;
        }

        TranslateLog.Write($"翻译成功[{scene}]：target={targetLanguage}，{text.Length} 字 → {reply.Translation.Length} 字，detected={reply.DetectedSourceLanguage ?? "-"}，{watch.ElapsedMilliseconds} ms");
        return new TranslateOutcome(reply.Translation, targetLanguage, reply.DetectedSourceLanguage);
    }
}
