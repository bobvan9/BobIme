using System.Drawing.Imaging;

namespace BobIme.Shell.Translate;

/// <summary>把整个虚拟桌面（所有显示器拼起来的那块）拍成一张位图，当截图翻译的底图。</summary>
internal static class ScreenCapture
{
    public static Bitmap CaptureVirtualScreen()
    {
        var area = SystemInformation.VirtualScreen;
        var bitmap = new Bitmap(Math.Max(1, area.Width), Math.Max(1, area.Height), PixelFormat.Format32bppRgb);
        try
        {
            using var g = Graphics.FromImage(bitmap);
            g.CopyFromScreen(area.Left, area.Top, 0, 0, area.Size, CopyPixelOperation.SourceCopy);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}
