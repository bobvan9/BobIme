using System.Text;

namespace BobIme.Shell.Translate;

/// <summary>
/// 把长文本切成不超过单次上限的块：优先按换行切，块之间用 <c>"\n"</c> 拼回去，段落换行不丢；
/// 单行本身就超长时退化成按长度硬切，块之间直接拼接（<c>""</c>），不往句子中间加换行。
/// </summary>
internal static class TranslateChunks
{
    public static (string[] Parts, string Joiner) Split(string text, int maxChars)
    {
        if (maxChars <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChars));
        }

        if (text.Length <= maxChars)
        {
            return ([text], "");
        }

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (lines.Any(line => line.Length > maxChars))
        {
            var hard = new List<string>();
            for (var i = 0; i < text.Length; i += maxChars)
            {
                hard.Add(text.Substring(i, Math.Min(maxChars, text.Length - i)));
            }

            return ([.. hard], "");
        }

        var chunks = new List<string>();
        var sb = new StringBuilder();
        foreach (var line in lines)
        {
            var extra = sb.Length == 0 ? line.Length : 1 + line.Length;
            if (sb.Length > 0 && sb.Length + extra > maxChars)
            {
                chunks.Add(sb.ToString());
                sb.Clear();
                sb.Append(line);
            }
            else
            {
                if (sb.Length > 0)
                {
                    sb.Append('\n');
                }

                sb.Append(line);
            }
        }

        if (sb.Length > 0)
        {
            chunks.Add(sb.ToString());
        }

        return ([.. chunks], "\n");
    }
}
