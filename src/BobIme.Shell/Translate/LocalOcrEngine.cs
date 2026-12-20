using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.ModelProvider;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Small;

namespace BobIme.Shell.Translate;

/// <summary>
/// 本机 OCR：PaddleOCR PP-OCRv6 中文小模型（Sdcb.SimdPaddleOCR，纯 C# 实现，模型随安装包带上，不联网）。
/// 进程里只加载一次模型：首次约 0.6 秒、占内存约 250 MB，之后单次识别约 30–500 毫秒。
/// 模型对象跟着进程走不释放；识别串行执行，避免同时多张图抢内存。
/// </summary>
internal static class LocalOcrEngine
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static PaddleOcrAll? _ocr;

    /// <summary>认出图里的文字：逐行返回，行之间用换行连接，没有文字返回空串。</summary>
    public static async Task<string> RecognizeAsync(Bitmap bitmap, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var ocr = _ocr ??= await PaddleOcrAll.LoadAsync(ChineseV6SmallModels.Default, null, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return Run(ocr, bitmap);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>把 32 位位图拷成连续缓冲区交给 OCR，收集识别出的非空行。</summary>
    public static string Run(PaddleOcrAll ocr, Bitmap bitmap)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            if (data.Stride <= 0)
            {
                throw new InvalidOperationException("图片内存行宽异常");
            }

            var buffer = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            var result = ocr.Run(buffer, data.Width, data.Height, data.Stride, ImagePixelFormat.Bgra32);
            var lines = new List<string>();
            foreach (var line in result.Lines)
            {
                var text = line.Text?.Trim() ?? "";
                if (text.Length > 0)
                {
                    lines.Add(text);
                }
            }

            return string.Join("\n", lines);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
