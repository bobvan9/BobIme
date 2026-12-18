using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace BobIme.Shell.Translate;

/// <summary>系统没装 OCR 语言包、或者识别过程整个坏掉时抛；Message 直接给人看。</summary>
internal sealed class OcrException : Exception
{
    public OcrException(string message) : base(message)
    {
    }
}

/// <summary>
/// 用 Windows 自带的 OCR（Windows.Media.Ocr，WinRT）在本机认图上的字，不联网、不引第三方库。
/// 机器上装了几个 OCR 语言包就每个都跑一遍（常见是 en-US 和 zh-Hans-CN），各自整理成文本后由 <see cref="OcrText.ChooseBest"/> 挑一份；
/// 小图先放大 2–3 倍再认（9–12 pt 的字原尺寸识别率明显不行）。要在后台线程上调用。
/// </summary>
internal static class ScreenOcr
{
    public static async Task<string> RecognizeAsync(Bitmap source, CancellationToken ct)
    {
        var languages = OcrEngine.AvailableRecognizerLanguages;
        if (languages.Count == 0)
        {
            throw new OcrException("系统里没有可用的 OCR 文字识别语言包，请到 Windows 设置 → 时间和语言 → 语言和区域 里添加语言后再试。");
        }

        var scale = OcrText.ScaleFor(source.Width, source.Height, (int)OcrEngine.MaxImageDimension);
        using var resized = Math.Abs(scale - 1) < 0.001 ? null : Resize(source, scale);
        var prepared = resized ?? source;

        using var ras = await EncodePngAsync(prepared);
        var decoder = await BitmapDecoder.CreateAsync(ras);
        using var software = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

        var readings = new List<OcrReading>();
        foreach (var language in languages)
        {
            ct.ThrowIfCancellationRequested();
            var engine = OcrEngine.TryCreateFromLanguage(language);
            if (engine is null)
            {
                continue;
            }

            try
            {
                var result = await engine.RecognizeAsync(software);
                var lines = result.Lines.Select(line => line.Words.Select(word => word.Text));
                readings.Add(new OcrReading(language.LanguageTag, OcrText.Compose(lines)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                TranslateLog.Write($"OCR 引擎 {language.LanguageTag} 出错：{ex.GetType().Name} {ex.Message}");
            }
        }

        return OcrText.ChooseBest(readings);
    }

    private static async Task<InMemoryRandomAccessStream> EncodePngAsync(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Png);
        var ras = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(ms.ToArray());
            await writer.StoreAsync();
            await writer.FlushAsync();
        }

        ras.Seek(0);
        return ras;
    }

    private static Bitmap Resize(Bitmap source, double scale)
    {
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.White);
        g.DrawImage(source, 0, 0, width, height);
        return bitmap;
    }
}
