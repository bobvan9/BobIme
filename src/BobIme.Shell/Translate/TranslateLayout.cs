using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace BobIme.Shell.Translate;

/// <summary>
/// 路线一覆盖层的排版计算（不碰窗口，方便单测）：归一化坐标 → 像素、最小字号与整选区自动选字号、背景取色、
/// 按给定字号换行（WrapLines/WrapAtFont）、右扩找不滚动的宽度（WidthToFitAtFont）。
/// 文字绘制、颜色选择、滚动条这些留在 <c>TranslateOverlayForm</c> 里做。
/// </summary>
public static class TranslateLayout
{
    /// <summary>截图翻译结果层的最小字号（磅），默认 10，可在设置里自行调整；结果层会放大到填满选区，这是缩小的下限。</summary>
    public const int DefaultOverlayFontPt = 10;

    /// <summary>可设最小字号的上限与下限（磅）。</summary>
    public const int MinOverlayFontPt = 6;
    public const int MaxOverlayFontPt = 72;

    /// <summary>把越界的最小字号夹回可设范围，设置读取和结果层构造共用。</summary>
    public static int ClampOverlayFontPt(int fontPt) =>
        Math.Clamp(fontPt, MinOverlayFontPt, MaxOverlayFontPt);

    /// <summary>把设定字号（磅）按屏幕 DPI 换算成 GDI+ Pixel 字体的像素大小；排版和绘制共用，避免两边 DPI 不一致。</summary>
    public static float OverlayFontPx(float fontPt, float dpiY) => ToPixel(fontPt, dpiY);

    private static float ToPixel(float pt, float dpiY) => pt * dpiY / 72f;

    /// <summary>盖住原文时框向外多盖一点，吃掉模型框偏紧和抗锯齿边缘（实测 1px 会漏出词尾的字）。</summary>
    public const float CoverInflate = 2f;

    /// <summary>译文和原文一样（模型照抄）就没必要盖。</summary>
    public static bool IsNoOp(TranslateBlock block) =>
        string.Equals(block.Text.Trim(), block.Translation.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>这块要不要画译文：不是无改动、像素框宽高都 ≥ 4；原文字号不参与判断，译文统一用设定字号。</summary>
    public static bool IsDrawable(TranslateBlock block, Size image) => UndrawableReason(block, image).Length == 0;

    /// <summary>这块为什么画不了（给排查日志看）：译文同原文、框太小几条都列出来；能画就是空串。</summary>
    public static string UndrawableReason(TranslateBlock block, Size image)
    {
        var reasons = new List<string>();
        if (IsNoOp(block))
        {
            reasons.Add("译文同原文");
        }

        var rect = block.ToPixelRect(image);
        if (rect.Width < 4f || rect.Height < 4f)
        {
            reasons.Add($"框 {rect.Width:0.#}×{rect.Height:0.#}px");
        }

        return string.Join("+", reasons);
    }

    /// <summary>整批都画不了时逐块列出原因（块1：…；块2：…），给排查日志用。</summary>
    public static string DescribeUndrawable(IReadOnlyList<TranslateBlock> blocks, Size image)
    {
        var parts = new List<string>(blocks.Count);
        for (var i = 0; i < blocks.Count; i++)
        {
            var reason = UndrawableReason(blocks[i], image);
            parts.Add($"块{i + 1}：{(reason.Length == 0 ? "可画" : reason)}");
        }

        return string.Join("；", parts);
    }

    public static List<TranslateBlock> Drawable(IReadOnlyList<TranslateBlock> blocks, Size image)
    {
        var list = new List<TranslateBlock>();
        foreach (var block in blocks)
        {
            if (!IsDrawable(block, image))
            {
                continue;
            }

            // 模型偶尔把合并过的整段又单独给其中一行再报一遍（译文是整段的子串、框叠在整段上），
            // 两层叠在一起会把译文盖花；同一段只留译文最长、框最大的那一块。
            var duplicate = list.FindIndex(existing => IsDuplicateBlock(existing, block, image));
            if (duplicate >= 0)
            {
                if (PreferDuplicate(block, list[duplicate], image))
                {
                    list[duplicate] = block;
                }

                continue;
            }

            list.Add(block);
        }

        return list;
    }

    /// <summary>
    /// 把模型返回的文字块合成整次框选唯一的区块：覆盖整张截图（0,0,1000,1000），按模型输出顺序把可画块的译文
    /// 用换行拼接起来，不带分块颜色/粗体/原字号，结果层只按这一整块采样一次背景和前景、按设定字号统一排版。
    /// 没有任何可画块时返回 null。
    /// </summary>
    public static TranslateBlock? SingleBlock(IReadOnlyList<TranslateBlock> blocks, Size image)
    {
        var drawable = Drawable(blocks, image);
        var parts = new List<string>(drawable.Count);
        foreach (var block in drawable)
        {
            var translation = block.Translation.Trim();
            if (translation.Length > 0)
            {
                parts.Add(translation);
            }
        }

        if (parts.Count == 0)
        {
            return null;
        }

        return new TranslateBlock(0, 0, 1000, 1000, "", string.Join("\n", parts), null, 0f, false, null);
    }

    private static bool IsDuplicateBlock(TranslateBlock a, TranslateBlock b, Size image)
    {
        var ta = Compact(a.Translation);
        var tb = Compact(b.Translation);
        if (ta.Length == 0 || tb.Length == 0)
        {
            return false;
        }

        var shorter = Math.Min(ta.Length, tb.Length);
        var longer = Math.Max(ta.Length, tb.Length);
        if (shorter * 10 < longer * 6)
        {
            return false;
        }

        if (!ta.Contains(tb, StringComparison.Ordinal) && !tb.Contains(ta, StringComparison.Ordinal))
        {
            return false;
        }

        var ra = a.ToPixelRect(image);
        var rb = b.ToPixelRect(image);
        var overlap = RectangleF.Intersect(ra, rb);
        if (overlap.Width <= 0 || overlap.Height <= 0)
        {
            return false;
        }

        var smaller = Math.Min(ra.Width * ra.Height, rb.Width * rb.Height);
        return smaller > 0 && overlap.Width * overlap.Height >= smaller * 0.08f;
    }

    private static bool PreferDuplicate(TranslateBlock candidate, TranslateBlock current, Size image)
    {
        var tc = Compact(candidate.Translation).Length;
        var te = Compact(current.Translation).Length;
        if (tc != te)
        {
            return tc > te;
        }

        var rc = candidate.ToPixelRect(image);
        var re = current.ToPixelRect(image);
        return rc.Width * rc.Height > re.Width * re.Height;
    }

    private static string Compact(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (!char.IsWhiteSpace(ch))
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 采样背景色：取框内出现最多的颜色（先按每通道高 5 位分桶找主桶，再在主桶里取精确众数）。
    /// 不用每通道中位数：清晰字体（尤其 ClearType 彩边）贴着字形的像素会把三通道中位数分别拉偏，
    /// 纯白底上盖出一块淡粉/淡绿的补丁。不取框外一圈：模型框常贴得很紧，甚至压到上一行文字或分隔条。
    /// 框和图片没有交集时返回 null（调用方再退到模型报的 bg_color）。
    /// </summary>
    public static Color? SampleBackground(Bitmap bitmap, Rectangle box)
    {
        var inner = Rectangle.Intersect(box, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
        if (inner.Width <= 0 || inner.Height <= 0)
        {
            return null;
        }

        const int shift = 3;
        const int levels = 1 << (8 - shift);
        var mask = (1 << shift) - 1;
        var bins = new int[levels * levels * levels];
        if (bitmap.PixelFormat == PixelFormat.Format32bppArgb)
        {
            var data = bitmap.LockBits(inner, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (data.Stride > 0)
                {
                    var row = new byte[inner.Width * 4];
                    for (var y = 0; y < inner.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                        for (var i = 0; i < row.Length; i += 4)
                        {
                            var r = row[i + 2] >> shift;
                            var g = row[i + 1] >> shift;
                            var b = row[i] >> shift;
                            bins[(r * levels + g) * levels + b]++;
                        }
                    }

                    var fastBestBin = 0;
                    for (var i = 1; i < bins.Length; i++)
                    {
                        if (bins[i] > bins[fastBestBin])
                        {
                            fastBestBin = i;
                        }
                    }

                    var fastExact = new int[1 << (3 * shift)];
                    for (var y = 0; y < inner.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                        for (var i = 0; i < row.Length; i += 4)
                        {
                            var b = row[i];
                            var g = row[i + 1];
                            var r = row[i + 2];
                            if ((((r >> shift) * levels + (g >> shift)) * levels + (b >> shift)) == fastBestBin)
                            {
                                fastExact[((r & mask) << (2 * shift)) | ((g & mask) << shift) | (b & mask)]++;
                            }
                        }
                    }

                    var fastBestExact = 0;
                    for (var i = 1; i < fastExact.Length; i++)
                    {
                        if (fastExact[i] > fastExact[fastBestExact])
                        {
                            fastBestExact = i;
                        }
                    }

                    var fastR = fastBestBin / (levels * levels);
                    var fastG = (fastBestBin / levels) % levels;
                    var fastB = fastBestBin % levels;
                    return Color.FromArgb(
                        255,
                        (fastR << shift) | ((fastBestExact >> (2 * shift)) & mask),
                        (fastG << shift) | ((fastBestExact >> shift) & mask),
                        (fastB << shift) | (fastBestExact & mask));
                }
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        for (var y = inner.Top; y < inner.Bottom; y++)
        {
            for (var x = inner.Left; x < inner.Right; x++)
            {
                var color = bitmap.GetPixel(x, y);
                bins[BinIndex(color, shift, levels)]++;
            }
        }

        var bestBin = 0;
        for (var i = 1; i < bins.Length; i++)
        {
            if (bins[i] > bins[bestBin])
            {
                bestBin = i;
            }
        }

        var exact = new int[1 << (3 * shift)];
        for (var y = inner.Top; y < inner.Bottom; y++)
        {
            for (var x = inner.Left; x < inner.Right; x++)
            {
                var color = bitmap.GetPixel(x, y);
                if (BinIndex(color, shift, levels) == bestBin)
                {
                    exact[((color.R & mask) << (2 * shift)) | ((color.G & mask) << shift) | (color.B & mask)]++;
                }
            }
        }

        var bestExact = 0;
        for (var i = 1; i < exact.Length; i++)
        {
            if (exact[i] > exact[bestExact])
            {
                bestExact = i;
            }
        }

        var rHigh = bestBin / (levels * levels);
        var gHigh = (bestBin / levels) % levels;
        var bHigh = bestBin % levels;
        return Color.FromArgb(
            255,
            (rHigh << shift) | ((bestExact >> (2 * shift)) & mask),
            (gHigh << shift) | ((bestExact >> shift) & mask),
            (bHigh << shift) | (bestExact & mask));
    }

    private static int BinIndex(Color color, int shift, int levels) =>
        ((color.R >> shift) * levels + (color.G >> shift)) * levels + (color.B >> shift);

    /// <summary>
    /// 按相对亮度选黑或白：比较两者与背景的对比度，哪个高选哪个（分界约 L=0.179）。
    /// 不用简单的 0.299R+0.587G+0.114B 阈值：中等亮度的棕色、金色背景上黑字的对比度比白字高，白字会发飘。
    /// </summary>
    public static Color ContrastColor(Color background) =>
        RelativeLuminance(background) >= 0.1791 ? Color.Black : Color.White;

    private static double RelativeLuminance(Color color)
    {
        static double Linear(byte value)
        {
            var s = value / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    /// <summary>自动选字号的搜索保护上限（磅）：远大于任何屏幕能放下的字号，避免判断函数恒不溢出时死循环。</summary>
    private const int FitSearchCeilingPt = 2048;

    /// <summary>
    /// 整选区自动选字号：以 <paramref name="minFontPt"/>（先夹回 6–72）为最小字号，向上找能让
    /// <paramref name="overflowsAtPt"/> 返回 false 的最大整数磅值（填满选区，上不封顶）；
    /// 连最小字号都溢出时返回最小字号，由结果层加滚动条。调用方用实际折行测量作判断（不是按字数估算）。
    /// </summary>
    public static int FitOverlayFontPt(int minFontPt, Func<int, bool> overflowsAtPt)
    {
        var min = ClampOverlayFontPt(minFontPt);
        if (overflowsAtPt(min))
        {
            return min;
        }

        var lo = min;
        var hi = Math.Min(FitSearchCeilingPt, min * 2);
        while (hi < FitSearchCeilingPt && !overflowsAtPt(hi))
        {
            lo = hi;
            hi = Math.Min(FitSearchCeilingPt, hi * 2);
        }

        if (!overflowsAtPt(hi))
        {
            return hi;
        }

        while (lo < hi - 1)
        {
            var mid = lo + (hi - lo) / 2;
            if (overflowsAtPt(mid))
            {
                hi = mid;
            }
            else
            {
                lo = mid;
            }
        }

        return lo;
    }

    public sealed record WrappedText(IReadOnlyList<string> Lines, float LineHeight, float ContentHeight, bool Overflows);

    /// <summary>
    /// 按给定字号折行：返回行表、单行高、总高，以及总高是否超过框高（+0.5 容差）。超了就由结果层加滚动条。
    /// <paramref name="widthForLine"/> 可选：按行号给该行可用宽度（比如顶部几行避让右上角图标，其余行恢复整宽）；
    /// 返回 null 时所有行都用 <paramref name="width"/>。
    /// </summary>
    public static WrappedText WrapAtFont(
        string text,
        float width,
        float fontPx,
        float boxHeight,
        Func<string, float, SizeF> measure,
        Func<int, float>? widthForLine = null)
    {
        var lines = WrapLines(text, width, fontPx, measure, widthForLine);
        var lineHeight = Math.Max(1f, measure("国Ag", fontPx).Height);
        var contentHeight = lineHeight * lines.Count;
        return new WrappedText(lines, lineHeight, contentHeight, contentHeight > boxHeight + 0.5f);
    }

    /// <summary>
    /// 原框比一行译文还矮时，以原框中心为基准把高度撑到一行高（夹在图片范围内）。
    /// 固定字号后小字原框可能装不下一行，撑开而不是裁掉半行或缩字；要先撑高再右扩，
    /// 默认 10pt 行高比多数原文字框高，不先撑高的话单行永远判超框、右扩永远不会成功。
    /// </summary>
    public static RectangleF GrowToMinHeight(RectangleF box, float minHeight, RectangleF bounds)
    {
        var height = Math.Min(Math.Max(box.Height, minHeight), bounds.Height);
        if (height <= box.Height)
        {
            return box;
        }

        var top = Math.Clamp(box.Top - (height - box.Height) / 2f, bounds.Top, bounds.Bottom - height);
        return new RectangleF(box.X, top, box.Width, height);
    }

    /// <summary>
    /// 原框在给定字号下放不下（要滚动）时，尝试向右扩宽到 ≤ maxWidth，找一个能单屏放下、不滚动的最小宽度。
    /// 原框已经放得下、或扩到 maxWidth 仍放不下（该滚动还得滚动）时返回 null——结果层不白扩。
    /// </summary>
    public static float? WidthToFitAtFont(
        string text,
        RectangleF box,
        float maxWidth,
        float fontPx,
        Func<string, float, SizeF> measure)
    {
        if (maxWidth <= box.Width + 0.5f)
        {
            return null;
        }

        if (!WrapAtFont(text, box.Width, fontPx, box.Height, measure).Overflows)
        {
            return null;
        }

        if (WrapAtFont(text, maxWidth, fontPx, box.Height, measure).Overflows)
        {
            return null;
        }

        var lo = box.Width;
        var hi = maxWidth;
        for (var i = 0; i < 24 && hi - lo > 0.05f; i++)
        {
            var mid = (lo + hi) / 2f;
            if (WrapAtFont(text, mid, fontPx, box.Height, measure).Overflows)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return hi;
    }

    /// <summary>
    /// 贪心折行：先按 \n 分段；空格不落行首（行首的空格丢弃），中文/全角/假名/谚文每字可断，
    /// 拉丁字母/数字连成词、整个词放不下才拆字；单个词比整行还宽也按字拆。返回折好的行（可能超过 maxLines，由调用方截）。
    /// </summary>
    public static List<string> WrapLines(
        string text,
        float maxWidth,
        float size,
        Func<string, float, SizeF> measure,
        Func<int, float>? widthForLine = null)
    {
        var lines = new List<string>();
        var paragraphs = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        float LineWidth() => Math.Max(1f, widthForLine is null ? maxWidth : widthForLine(lines.Count));
        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Length == 0)
            {
                lines.Add("");
                continue;
            }

            var current = new System.Text.StringBuilder();
            foreach (var token in Tokenize(paragraph))
            {
                if (char.IsWhiteSpace(token[0]))
                {
                    if (current.Length > 0)
                    {
                        current.Append(token);
                    }

                    continue;
                }

                if (measure(current.ToString() + token, size).Width <= LineWidth())
                {
                    current.Append(token);
                    continue;
                }

                if (current.Length > 0)
                {
                    lines.Add(current.ToString().TrimEnd());
                    current.Clear();
                }

                if (measure(token, size).Width <= LineWidth())
                {
                    current.Append(token);
                    continue;
                }

                foreach (var ch in token)
                {
                    if (current.Length > 0 && measure(current.ToString() + ch, size).Width > LineWidth())
                    {
                        lines.Add(current.ToString());
                        current.Clear();
                    }

                    current.Append(ch);
                }
            }

            lines.Add(current.ToString().TrimEnd());
        }

        return lines;
    }

    /// <summary>点 (point) 落在哪个可画的块里（后画的在上，倒序找），没有返回 -1。</summary>
    public static int BlockAt(IReadOnlyList<TranslateBlock> blocks, Size image, Point point)
    {
        for (var i = blocks.Count - 1; i >= 0; i--)
        {
            if (blocks[i].ToPixelRect(image).Contains(point))
            {
                return i;
            }
        }

        return -1;
    }

    private static List<string> Tokenize(string paragraph)
    {
        var tokens = new List<string>();
        var latin = new System.Text.StringBuilder();
        foreach (var ch in paragraph)
        {
            if (char.IsWhiteSpace(ch))
            {
                FlushLatin(tokens, latin);
                tokens.Add(ch.ToString());
            }
            else if (IsBreakable(ch))
            {
                FlushLatin(tokens, latin);
                tokens.Add(ch.ToString());
            }
            else
            {
                latin.Append(ch);
            }
        }

        FlushLatin(tokens, latin);
        return tokens;
    }

    private static void FlushLatin(List<string> tokens, System.Text.StringBuilder latin)
    {
        if (latin.Length > 0)
        {
            tokens.Add(latin.ToString());
            latin.Clear();
        }
    }

    private static bool IsBreakable(char c) => c switch
    {
        >= '\u2E80' and <= '\u9FFF' => true,
        >= '\uAC00' and <= '\uD7AF' => true,
        >= '\uF900' and <= '\uFAFF' => true,
        >= '\uFF00' and <= '\uFFEF' => true,
        _ => false,
    };
}
