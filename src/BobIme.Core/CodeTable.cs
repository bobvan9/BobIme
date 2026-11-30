using System.Text;

namespace BobIme.Core;

/// <summary>
/// 码表的读法：五笔按码长分带查（简码先出），拼音按首字母分桶、桶内词频降序查（高频词先出）。
/// 两本都分四段出：常用单字 → 词组 → 生僻单字（GB2312 之外的）→ 图标（不是汉字的单字符），
/// 各段维持原本那一套次序。
/// </summary>
public sealed record CodeTableFormat(int MaxCodeLength, CandidateSource Source, bool RankByWeight)
{
    public static readonly CodeTableFormat Wubi = new(4, CandidateSource.Wubi, false);

    public static readonly CodeTableFormat Pinyin = new(16, CandidateSource.Pinyin, true);
}

/// <summary>
/// 码表。五笔这类没有权重列的按码长分带存储，查询前缀时短码（简码）先出；
/// 拼音这类带词频的按首字母分桶、桶内词频降序，查前缀时高频词先出。
/// 生僻字（不在 <see cref="CommonChars"/> 里的单字）不管哪本表都排在词组后面，
/// 不是汉字的单字符（emoji、西里尔字母这类，词库表尾挂了一批）再往后垫底。
/// </summary>
public sealed class CodeTable
{
    /// <summary>拼音桶里四段的数目：常用单字、词组、生僻单字、图标。</summary>
    private const int Segments = 4;

    private readonly Candidate[][] _bands;
    private readonly Candidate[][] _byHead;

    /// <summary>每个拼音桶四段的分界：五个下标，第 n 段是 [n] 到 [n+1]。</summary>
    private readonly int[][] _headBounds;

    public CodeTable(IReadOnlyList<Candidate> entries, CodeTableFormat? format = null)
    {
        format ??= CodeTableFormat.Wubi;
        ArgumentOutOfRangeException.ThrowIfLessThan(format.MaxCodeLength, 1);
        Format = format;
        MaxCodeLength = format.MaxCodeLength;

        if (format.RankByWeight)
        {
            // 词频降序；同权重退回码表原始次序，保证每轮加载结果一致。
            // 前缀不可能跨首字母命中，所以按首字母切成 26 桶，一次按键只扫其中一个桶。
            // 桶内在加载时就把四段排好（常用单字 → 词组 → 生僻单字 → 图标，段内仍是词频序），
            // 查询顺序扫到够数就停，不用为分堆把整个桶扫完。
            _bands = [];
            var heads = new List<Candidate>[26];
            for (var i = 0; i < heads.Length; i++)
            {
                heads[i] = [];
            }

            foreach (var e in entries.OrderByDescending(e => e.Weight).ThenBy(e => e.Index))
            {
                heads[e.Code[0] - 'a'].Add(e);
            }

            var arranged = heads.Select(Arrange).ToArray();
            _byHead = [.. arranged.Select(a => a.Items)];
            _headBounds = [.. arranged.Select(a => a.Bounds)];
        }
        else
        {
            _byHead = [];
            _headBounds = [];
            _bands = new Candidate[MaxCodeLength + 1][];
            for (var len = 1; len <= MaxCodeLength; len++)
            {
                var band = new List<Candidate>();
                foreach (var e in entries)
                {
                    if (e.Code.Length == len)
                    {
                        band.Add(e);
                    }
                }

                // 同码内保留码表原始次序：极点系码表的行号本身就是按词频排的。
                _bands[len] = [.. band.OrderBy(e => e.Code, StringComparer.Ordinal).ThenBy(e => e.Index)];
            }
        }

        Count = entries.Count;
    }

    public CodeTableFormat Format { get; }

    public CandidateSource Source => Format.Source;

    public int MaxCodeLength { get; }

    public int Count { get; }

    /// <summary>本表这一侧的词序规则；空表时查询结果原样返回。</summary>
    public IReadOnlyList<WordOrder> WordOrders { get; set; } = [];

    /// <summary>返回所有以 <paramref name="prefix"/> 开头的词条；同词条只出现一次。</summary>
    public IReadOnlyList<Candidate> Query(string prefix, int limit = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (prefix.Length is 0 || prefix.Length > MaxCodeLength || limit <= 0)
        {
            return [];
        }

        return WordOrder.Apply(
            Format.RankByWeight ? QueryByWeight(prefix, limit) : QueryByBand(prefix, limit), WordOrders, prefix, Source);
    }

    /// <summary>
    /// 分带查：常用单字先出，其后是词组，生僻单字再往后，不是汉字的单字符垫底；
    /// 四段各自维持原本的次序——常用单字里仍按码长由短到长，所以简码先出这条还在。
    /// </summary>
    private IReadOnlyList<Candidate> QueryByBand(string prefix, int limit)
    {
        var common = new List<Candidate>();
        var phrases = new List<Candidate>();
        var rare = new List<Candidate>();
        var icons = new List<Candidate>();

        for (var len = prefix.Length; len <= MaxCodeLength; len++)
        {
            var band = _bands[len];
            for (var i = LowerBound(band, prefix); i < band.Length; i++)
            {
                var candidate = band[i];
                if (!candidate.Code.StartsWith(prefix, StringComparison.Ordinal))
                {
                    break;
                }

                Collect(candidate, common, phrases, rare, icons);
            }
        }

        return Merge(common, phrases, rare, icons, limit);
    }

    /// <summary>
    /// 按词频查：只扫前缀首字母那一桶，桶内已在加载时分好四段。
    /// 每段里先给「码正好敲满」的一组（打 pi 先出 皮、批、匹），再按词频接更长的码
    /// （平 ping、片 pian 这时才轮到）；段与段的先后不变，凑够数就停。
    /// </summary>
    private IReadOnlyList<Candidate> QueryByWeight(string prefix, int limit)
    {
        // 加载器把编码统一成小写字母，所以非小写开头的前缀必然没有命中。
        if (prefix[0] is < 'a' or > 'z')
        {
            return [];
        }

        var bucket = _byHead[prefix[0] - 'a'];
        var bounds = _headBounds[prefix[0] - 'a'];
        var result = new List<Candidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var seg = 0; seg < Segments; seg++)
        {
            var from = bounds[seg];
            var to = bounds[seg + 1];

            // 敲满这一码：同码的字都在同一段里按词频原序，一遍扫完。
            for (var i = from; i < to; i++)
            {
                var candidate = bucket[i];
                if (candidate.Code == prefix && seen.Add(candidate.Text))
                {
                    result.Add(candidate);
                    if (result.Count >= limit)
                    {
                        return result;
                    }
                }
            }

            for (var i = from; i < to; i++)
            {
                var candidate = bucket[i];
                if (candidate.Code.Length > prefix.Length
                    && candidate.Code.StartsWith(prefix, StringComparison.Ordinal)
                    && seen.Add(candidate.Text))
                {
                    result.Add(candidate);
                    if (result.Count >= limit)
                    {
                        return result;
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 把一个桶按常用单字、词组、生僻单字、图标四段重排，段内保持原次序（词频降序），
    /// 同时记下四段的分界给查询用。
    /// </summary>
    private static (Candidate[] Items, int[] Bounds) Arrange(List<Candidate> bucket)
    {
        var common = new List<Candidate>(bucket.Count);
        var phrases = new List<Candidate>(bucket.Count);
        var rare = new List<Candidate>(bucket.Count);
        var icons = new List<Candidate>(bucket.Count);
        foreach (var candidate in bucket)
        {
            Collect(candidate, common, phrases, rare, icons);
        }

        var items = new Candidate[bucket.Count];
        var at = 0;
        common.CopyTo(items, at);
        at += common.Count;
        var bounds = new int[Segments + 1];
        bounds[1] = at;
        phrases.CopyTo(items, at);
        at += phrases.Count;
        bounds[2] = at;
        rare.CopyTo(items, at);
        at += rare.Count;
        bounds[3] = at;
        icons.CopyTo(items, at);
        bounds[Segments] = bucket.Count;
        return (items, bounds);
    }

    private static void Collect(
        Candidate candidate, List<Candidate> common, List<Candidate> phrases, List<Candidate> rare, List<Candidate> icons)
    {
        if (!IsSingleChar(candidate.Text))
        {
            phrases.Add(candidate);
            return;
        }

        // 词库表尾挂了一批 emoji 和西里尔字母，它们也是单字符，但用户要的词永远在后面。
        if (!IsHanChar(candidate.Text))
        {
            icons.Add(candidate);
        }
        else if (candidate.Text.Length == 1 && CommonChars.Contains(candidate.Text[0]))
        {
            common.Add(candidate);
        }
        else
        {
            rare.Add(candidate);
        }
    }

    /// <summary>四段按次序拼起来，同一词条只留第一次出现，凑够 limit 就停。</summary>
    private static IReadOnlyList<Candidate> Merge(
        List<Candidate> common, List<Candidate> phrases, List<Candidate> rare, List<Candidate> icons, int limit)
    {
        var result = new List<Candidate>(Math.Min(limit, common.Count + phrases.Count + rare.Count + icons.Count));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Add(common);
        Add(phrases);
        Add(rare);
        Add(icons);
        return result;

        void Add(List<Candidate> part)
        {
            foreach (var candidate in part)
            {
                if (result.Count >= limit)
                {
                    return;
                }

                if (seen.Add(candidate.Text))
                {
                    result.Add(candidate);
                }
            }
        }
    }

    /// <summary>
    /// 单字的判据是「一个字符」：词库里有落在辅助平面的生僻字，一个字符写成一对代理，
    /// 光看 <see cref="string.Length"/> 会把它们错分成词组。
    /// </summary>
    private static bool IsSingleChar(string text) =>
        text.Length == 1 || (text.Length == 2 && char.IsHighSurrogate(text[0]) && char.IsLowSurrogate(text[1]));

    /// <summary>
    /// 汉字判据：拼音表里有扩展 H 区的字（U+31350–U+323AF），按 <see cref="char"/> 看只是代理对，
    /// 得按码位判；范围外的单字符（emoji、西里尔字母、符号）算图标。
    /// </summary>
    private static bool IsHanChar(string text) => Rune.GetRuneAt(text, 0).Value is
        (>= 0x4E00 and <= 0x9FFF) or     // 基本区
        (>= 0x3400 and <= 0x4DBF) or     // 扩展 A
        (>= 0xF900 and <= 0xFAFF) or     // 兼容汉字
        (>= 0x20000 and <= 0x2FA1F) or   // 扩展 B–F、扩展 I、兼容补充
        (>= 0x30000 and <= 0x323AF);     // 扩展 G、H

    private static int LowerBound(Candidate[] band, string prefix)
    {
        var lo = 0;
        var hi = band.Length;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (string.CompareOrdinal(band[mid].Code, prefix) < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }
}
