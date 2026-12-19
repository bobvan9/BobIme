using System.Drawing;

namespace BobIme.Shell.Translate;

/// <summary>
/// 路线一覆盖层的排版计算（不碰窗口，方便单测）：归一化坐标 → 像素、字号估算、背景取色、
/// 缩字换行（FitText/WrapLines）、点击命中哪一块。文字绘制、颜色选择这些留在 <c>TranslateOverlayForm</c> 里做。
/// </summary>
public static class TranslateLayout
{
    /// <summary>估算字号小于这个像素数的块认为太小、不值得盖译文，保持原样。</summary>
    public const float MinCoverFontPx = 10f;

    /// <summary>缩字的下限：再小就不缩了（宁可溢一点或截断），小于它的块视为放不下。</summary>
    public const float MinFitFontPx = 6.5f;

    /// <summary>单行文字块至少允许折成两行；整段合并的块按框高另算，最多 MaxLinesCap 行。</summary>
    public const int MaxLines = 2;

    public const int MaxLinesCap = 8;

    /// <summary>盖住原文时框向外多盖一点，吃掉模型框偏紧和抗锯齿边缘（实测 1px 会漏出词尾的字）。</summary>
    public const float CoverInflate = 2f;

    /// <summary>译文和原文一样（模型照抄）就没必要盖。</summary>
    public static bool IsNoOp(TranslateBlock block) =>
        string.Equals(block.Text.Trim(), block.Translation.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 起始字号（像素）。模型报的 font_size_px 实测是 0–1000 归一化高度（乘图高除 1000 才是像素）；
    /// 但有的模型或旧数据可能直接报像素。规则：归一到像素后 ≥ MinFitFontPx 就按归一化值用；
    /// 否则如果它有 [MinFitFontPx, 框高] 之间，就当像素用；都不是就给个最小可读字号（不超过框高）。
    /// 最终不超过框高（字号不会比框还高）。FontSizePx ≤ 0 时退化为框高。
    /// </summary>
    public static float StartFontPx(TranslateBlock block, Size image)
    {
        var height = Math.Max(1f, block.ToPixelRect(image).Height);
        if (block.FontSizePx <= 0)
        {
            return height;
        }

        var fromNorm = block.FontSizePx * image.Height / 1000f;
        if (fromNorm >= MinFitFontPx)
        {
            return Math.Min(fromNorm, height);
        }

        if (block.FontSizePx >= MinFitFontPx && block.FontSizePx <= height)
        {
            return block.FontSizePx;
        }

        return Math.Min(height, Math.Max(MinFitFontPx, fromNorm));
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

    /// <summary>各通道取中位数（偶数个取中间两个平均）。空表返回白色。</summary>
    public static Color MedianColor(IReadOnlyList<Color> colors)
    {
        if (colors.Count == 0)
        {
            return Color.White;
        }

        return Color.FromArgb(
            255,
            ChannelMedian(colors, c => c.R),
            ChannelMedian(colors, c => c.G),
            ChannelMedian(colors, c => c.B));
    }

    /// <summary>
    /// 采样背景色：取框内像素的每通道中位数。文字笔画只占框内少部分，背景是多数。
    /// 不取框外一圈：模型的框常常贴得很紧，甚至压到上一行文字或相邻的深色分隔条上，框外反而更容易采错。
    /// 框和图片没有交集时返回 null（调用方再退到模型报的 bg_color）。
    /// </summary>
    public static Color? SampleBackground(Bitmap bitmap, Rectangle box)
    {
        var inner = Rectangle.Intersect(box, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
        if (inner.Width <= 0 || inner.Height <= 0)
        {
            return null;
        }

        var samples = new List<Color>(inner.Width * inner.Height);
        for (var y = inner.Top; y < inner.Bottom; y++)
        {
            for (var x = inner.Left; x < inner.Right; x++)
            {
                samples.Add(bitmap.GetPixel(x, y));
            }
        }

        return MedianColor(samples);
    }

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

    public sealed record TextFit(float FontPx, IReadOnlyList<string> Lines, bool Fits);

    /// <summary>
    /// 在框内给译文找最大的字号（最多 maxLines 行）：startPx 放不下就二分缩小到 [minPx, startPx] 里最大的能放下的字号；
    /// 连 minPx 都放不下则返回 Fits=false（行按 minPx 折好，调用方照画、靠 clip 裁掉溢出）。
    /// measure 返回 (宽, 单行高)；"放得下" = 折行数 ≤ maxLines 且 行高 × 行数 ≤ 框高（+0.5 容差）。
    /// </summary>
    public static TextFit FitText(string text, SizeF boxSize, float startPx, Func<string, float, SizeF> measure, int maxLines = MaxLines, float minPx = MinFitFontPx)
    {
        var start = Math.Max(startPx, minPx);
        var linesAtMin = WrapLines(text, boxSize.Width, minPx, measure);
        if (!FitsAt(linesAtMin, minPx, measure, boxSize, maxLines))
        {
            return new TextFit(minPx, TrimLines(linesAtMin, maxLines), false);
        }

        var linesAtStart = WrapLines(text, boxSize.Width, start, measure);
        if (FitsAt(linesAtStart, start, measure, boxSize, maxLines))
        {
            return new TextFit(start, linesAtStart, true);
        }

        var lo = minPx;
        var hi = start;
        List<string> best = linesAtMin;
        for (var i = 0; i < 16 && hi - lo > 0.2f; i++)
        {
            var mid = (lo + hi) / 2f;
            var lines = WrapLines(text, boxSize.Width, mid, measure);
            if (FitsAt(lines, mid, measure, boxSize, maxLines))
            {
                lo = mid;
                best = lines;
            }
            else
            {
                hi = mid;
            }
        }

        return new TextFit(lo, best, true);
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

    private static bool FitsAt(List<string> lines, float size, Func<string, float, SizeF> measure, SizeF boxSize, int maxLines)
    {
        if (lines.Count == 0 || lines.Count > maxLines)
        {
            return false;
        }

        var lineHeight = measure("国Ag", size).Height;
        return lineHeight * lines.Count <= boxSize.Height + 0.5f;
    }

    private static List<string> TrimLines(List<string> lines, int maxLines) =>
        lines.Count <= maxLines ? lines : lines.GetRange(0, maxLines);

    private static int ChannelMedian(IReadOnlyList<Color> colors, Func<Color, int> channel)
    {
        var values = new int[colors.Count];
        for (var i = 0; i < colors.Count; i++)
        {
            values[i] = channel(colors[i]);
        }

        Array.Sort(values);
        var mid = values.Length / 2;
        return values.Length % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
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
