using System.Drawing;

namespace BobIme.Shell.Translate;

/// <summary>
/// 路线一覆盖层的排版计算（不碰窗口，方便单测）：归一化坐标 → 像素、字号估算、背景取色、
/// 按起始字号换行（WrapLines/WrapAtFont）、右扩找不滚动的宽度（WidthToFitAtFont）、点击命中哪一块。
/// 文字绘制、颜色选择、滚动条这些留在 <c>TranslateOverlayForm</c> 里做。
/// </summary>
public static class TranslateLayout
{
    /// <summary>估算字号小于这个像素数的块认为太小、不值得盖译文，保持原样。</summary>
    public const float MinCoverFontPx = 10f;

    /// <summary>字号估算的下限：小于它的归一字号/像素值按最小可读字号 6.5px 算。</summary>
    public const float MinFontPx = 6.5f;

    /// <summary>盖住原文时框向外多盖一点，吃掉模型框偏紧和抗锯齿边缘（实测 1px 会漏出词尾的字）。</summary>
    public const float CoverInflate = 2f;

    /// <summary>译文和原文一样（模型照抄）就没必要盖。</summary>
    public static bool IsNoOp(TranslateBlock block) =>
        string.Equals(block.Text.Trim(), block.Translation.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 起始字号（像素）。模型报的 font_size_px 实测是 0–1000 归一化高度（乘图高除 1000 才是像素）；
    /// 但有的模型或旧数据可能直接报像素。规则：归一到像素后 ≥ MinFontPx 就按归一化值用；
    /// 否则如果它在 [MinFontPx, 框高] 之间，就当像素用；都不是就给个最小可读字号（不超过框高）。
    /// 最终不超过框高（字号不会比框还高）。FontSizePx ≤ 0 时退化为框高。结果层不再缩字，放不下靠滚动条。
    /// </summary>
    public static float StartFontPx(TranslateBlock block, Size image)
    {
        var height = Math.Max(1f, block.ToPixelRect(image).Height);
        if (block.FontSizePx <= 0)
        {
            return height;
        }

        var fromNorm = block.FontSizePx * image.Height / 1000f;
        if (fromNorm >= MinFontPx)
        {
            return Math.Min(fromNorm, height);
        }

        if (block.FontSizePx >= MinFontPx && block.FontSizePx <= height)
        {
            return block.FontSizePx;
        }

        return Math.Min(height, Math.Max(MinFontPx, fromNorm));
    }

    /// <summary>这块要不要画译文：不是无改动、像素框宽高都 ≥ 4、估算字号 ≥ MinCoverFontPx。</summary>
    public static bool IsDrawable(TranslateBlock block, Size image) => UndrawableReason(block, image).Length == 0;

    /// <summary>这块为什么画不了（给排查日志看）：译文同原文、框太小、字号太小几条都列出来；能画就是空串。</summary>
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

        var font = StartFontPx(block, image);
        if (font < MinCoverFontPx)
        {
            reasons.Add($"字号 {font:0.0}px<{MinCoverFontPx:0}");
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

    public sealed record WrappedText(IReadOnlyList<string> Lines, float LineHeight, float ContentHeight, bool Overflows);

    /// <summary>
    /// 按给定字号折行（不缩字）：返回行表、单行高、总高，以及总高是否超过框高（+0.5 容差）。超了就由结果层加滚动条。
    /// </summary>
    public static WrappedText WrapAtFont(string text, float width, float fontPx, float boxHeight, Func<string, float, SizeF> measure)
    {
        var lines = WrapLines(text, width, fontPx, measure);
        var lineHeight = Math.Max(1f, measure("国Ag", fontPx).Height);
        var contentHeight = lineHeight * lines.Count;
        return new WrappedText(lines, lineHeight, contentHeight, contentHeight > boxHeight + 0.5f);
    }

    /// <summary>
    /// 原框在起始字号下放不下（要滚动）时，尝试向右扩宽到 ≤ maxWidth，找一个能单屏放下、不滚动的最小宽度。
    /// 原框已经放得下、或扩到 maxWidth 仍放不下（该滚动还得滚动）时返回 null——结果层不缩字、也不白扩。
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
    public static List<string> WrapLines(string text, float maxWidth, float size, Func<string, float, SizeF> measure)
    {
        var lines = new List<string>();
        var paragraphs = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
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

                if (measure(current.ToString() + token, size).Width <= maxWidth)
                {
                    current.Append(token);
                    continue;
                }

                if (current.Length > 0)
                {
                    lines.Add(current.ToString().TrimEnd());
                    current.Clear();
                }

                if (measure(token, size).Width <= maxWidth)
                {
                    current.Append(token);
                    continue;
                }

                foreach (var ch in token)
                {
                    if (current.Length > 0 && measure(current.ToString() + ch, size).Width > maxWidth)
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
