using System.Text;

namespace BobIme.Shell.Translate;

/// <summary>一个 OCR 引擎认出来的一份结果：引擎的语种标记（如 zh-Hans-CN、en-US）和整理后的文本。</summary>
public sealed record OcrReading(string Language, string Text);

/// <summary>
/// OCR 结果的纯文本整理，不碰 WinRT，好单测。
/// Windows 自带 OCR 按「词」切分并用空格拼接，中文词之间也多出空格（「你 好 世 界」），中日韩文字之间要把这些空格拿掉；
/// 机器上通常装了不止一个 OCR 引擎（中、英……），每个都认一遍再挑最靠谱的一份。
/// </summary>
public static class OcrText
{
    public static bool IsCjk(char c) => c switch
    {
        >= '\u2E80' and <= '\u9FFF' => true, // 部首、CJK 符号标点、假名、汉字（含扩展 A）
        >= '\uAC00' and <= '\uD7AF' => true, // 谚文音节
        >= '\uF900' and <= '\uFAFF' => true, // 兼容汉字
        >= '\uFF00' and <= '\uFFEF' => true, // 全角标点、半角片假名
        _ => false,
    };

    public static bool IsHan(char c) => c is (>= '\u3400' and <= '\u4DBF') or (>= '\u4E00' and <= '\u9FFF') or (>= '\uF900' and <= '\uFAFF');

    public static bool IsKana(char c) => c is (>= '\u3040' and <= '\u30FF') or (>= '\u31F0' and <= '\u31FF');

    public static bool IsHangul(char c) => c is (>= '\uAC00' and <= '\uD7AF') or (>= '\u1100' and <= '\u11FF') or (>= '\u3130' and <= '\u318F');

    public static bool HasHan(string text) => text.Any(IsHan);

    public static bool HasKana(string text) => text.Any(IsKana);

    public static bool HasHangul(string text) => text.Any(IsHangul);

    /// <summary>像中文：有汉字，且没有假名、谚文（日文、韩文里也有汉字，不能只看汉字）。</summary>
    public static bool LooksChinese(string text) => HasHan(text) && !HasKana(text) && !HasHangul(text);

    /// <summary>把一行里的词拼起来：两边都是非中日韩文字时补一个空格，挨到中日韩文字就直接连上。</summary>
    public static string JoinWords(IEnumerable<string> words)
    {
        var sb = new StringBuilder();
        foreach (var raw in words)
        {
            var word = raw.Trim();
            if (word.Length == 0)
            {
                continue;
            }

            if (sb.Length > 0 && !IsCjk(sb[^1]) && !IsCjk(word[0]))
            {
                sb.Append(' ');
            }

            sb.Append(word);
        }

        return sb.ToString();
    }

    /// <summary>多行按换行符接起来，空行丢掉。</summary>
    public static string Compose(IEnumerable<IEnumerable<string>> lines)
    {
        var sb = new StringBuilder();
        foreach (var words in lines)
        {
            var line = JoinWords(words);
            if (line.Length == 0)
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append(line);
        }

        return sb.ToString();
    }

    /// <summary>
    /// 多个引擎的结果里挑最靠谱的一份：有假名的优先（日文引擎）；否则中日韩文字最多的优先（中文引擎读汉字最准）；
    /// 都不含中日韩文字时用非中文引擎的结果（英文引擎读拉丁字母最准），没有就挑最长的。
    /// </summary>
    public static string ChooseBest(IReadOnlyList<OcrReading> readings)
    {
        var usable = readings.Where(r => !string.IsNullOrWhiteSpace(r.Text)).ToList();
        if (usable.Count == 0)
        {
            return "";
        }

        var kana = usable.Where(r => HasKana(r.Text)).OrderByDescending(r => CountKana(r.Text)).FirstOrDefault();
        if (kana is not null)
        {
            return kana.Text;
        }

        var cjk = usable.Where(r => CountCjk(r.Text) > 0).OrderByDescending(r => CountCjk(r.Text)).FirstOrDefault();
        if (cjk is not null)
        {
            return cjk.Text;
        }

        var latin = usable.Where(r => !r.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Text.Length).FirstOrDefault();
        return (latin ?? usable.OrderByDescending(r => r.Text.Length).First()).Text;
    }

    /// <summary>
    /// 送进 OCR 前的缩放倍数：截图里的字常常只有 9–12 pt，原尺寸识别率明显不行，放大 2–3 倍好很多；
    /// 超过引擎的图片上限就得缩回去（引擎的 MaxImageDimension 是 10000 像素）。
    /// </summary>
    public static double ScaleFor(int width, int height, int maxDimension)
    {
        if (width <= 0 || height <= 0)
        {
            return 1;
        }

        var maxSide = Math.Max(width, height);
        var scale = maxSide <= 500 ? 3.0 : maxSide <= 1200 ? 2.0 : 1.0;
        if (maxDimension > 0 && maxSide * scale > maxDimension)
        {
            scale = (double)maxDimension / maxSide;
        }

        return scale;
    }

    private static int CountCjk(string text)
    {
        var count = 0;
        foreach (var c in text)
        {
            if (IsCjk(c))
            {
                count++;
            }
        }

        return count;
    }

    private static int CountKana(string text)
    {
        var count = 0;
        foreach (var c in text)
        {
            if (IsKana(c))
            {
                count++;
            }
        }

        return count;
    }
}
