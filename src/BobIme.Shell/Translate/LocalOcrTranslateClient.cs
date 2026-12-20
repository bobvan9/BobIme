using System.Diagnostics;
using System.Drawing;

namespace BobIme.Shell.Translate;

/// <summary>
/// 路线二截图翻译：先用本机 OCR 认出选区里的文字（图片不上传），再把文字交给所选的云端文本翻译（必应网页翻译、微软翻译或讯飞机器翻译）。
/// 译文按整选区一块显示，和路线一的整选区单块一样铺满选区。
/// </summary>
internal static class LocalOcrTranslateClient
{
    public static async Task<IReadOnlyList<TranslateBlock>> TranslateScreenshotAsync(
        Bitmap crop,
        string target,
        TranslateTextProvider provider,
        MicrosoftTranslateCredential microsoft,
        XfyunTranslateCredential xfyun,
        CancellationToken ct,
        Action<TranslateWaitProgress>? progress = null)
    {
        const string scene = "截图翻译";
        progress?.Invoke(new TranslateWaitProgress(TranslateWaitPhase.Recognizing, 0));
        var watch = Stopwatch.StartNew();
        string recognized;
        try
        {
            recognized = await LocalOcrEngine.RecognizeAsync(crop, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            TranslateLog.Write($"截图翻译：本机 OCR 出错 {ex.GetType().Name} {TranslateLog.Clip(ex.Message, 120)}");
            throw new TranslateException("", $"本机 OCR 识别失败：{ex.Message}");
        }

        var ocrMs = watch.ElapsedMilliseconds;
        if (recognized.Length == 0)
        {
            TranslateLog.Write($"截图翻译：本机 OCR 没认出文字（{crop.Width}×{crop.Height}，{ocrMs} ms）");
            throw new TranslateException("", "没有识别到文字，请重新框选一块带文字的区域。");
        }

        var providerName = TextTranslateRouter.ProviderName(provider);
        TranslateLog.Write($"截图翻译：本机 OCR 认出 {recognized.Length} 字（{crop.Width}×{crop.Height}，{ocrMs} ms），发给{providerName}");
        var outcome = await TextTranslateRouter
            .TranslateAsync(provider, recognized, target, microsoft ?? MicrosoftTranslateCredential.Empty, xfyun ?? XfyunTranslateCredential.Empty, scene, ct, progress: null, wait: progress)
            .ConfigureAwait(false);
        return [new TranslateBlock(0, 0, 1000, 1000, recognized, outcome.Translation, null, 0f, false, null)];
    }
}
