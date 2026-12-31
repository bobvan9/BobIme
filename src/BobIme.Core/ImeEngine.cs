namespace BobIme.Core;

/// <summary>
/// 与按键捕获、候选窗绘制都无关的组码状态机：喂进字母，吐出缓冲和候选。
/// 可以挂多套码表，候选按码表顺序合并，所以五笔候选永远排在拼音候选前面。
/// </summary>
public sealed class ImeEngine
{
    /// <summary>自动上屏只到三码为止，四码要等空格。</summary>
    private const int AutoCommitCodeLimit = 4;

    /// <summary>
    /// 一次至少缓存这么多条候选：<c>a</c>、<c>zhong</c> 这类前缀能命中上千条，全存下来不值当；
    /// 但缓存太浅深处就翻不到，按条数封顶再取整到整页，页大小调小了条数也不缩水。
    /// </summary>
    private const int MinCachedCandidates = 100;

    private readonly CodeTable[] _tables;
    private CodeTable[] _active;
    private int _maxLength;
    private CandidateSource? _activeSource;
    private string _buffer = "";
    private IReadOnlyList<Candidate> _matches = [];
    private IReadOnlyList<Candidate> _candidates = [];
    private int _pageIndex;
    private int _pageSize = 9;
    private readonly IReadOnlyList<WordOrder>[] _ordersBySource = [[], []];
    private readonly CodeTable[][] _bySource = [[], []];

    public ImeEngine(CodeTable table) : this([table])
    {
    }

    public ImeEngine(IReadOnlyList<CodeTable> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentOutOfRangeException.ThrowIfZero(tables.Count);
        _tables = [.. tables];
        _active = _tables;
        _bySource[(int)CandidateSource.Wubi] = [.. _tables.Where(t => t.Source == CandidateSource.Wubi)];
        _bySource[(int)CandidateSource.Pinyin] = [.. _tables.Where(t => t.Source == CandidateSource.Pinyin)];
        _maxLength = _tables.Max(t => t.MaxCodeLength);
    }

    /// <summary>
    /// 只挂某一类码表：<see cref="CandidateSource.Wubi"/> 是纯五笔，
    /// <see cref="CandidateSource.Pinyin"/> 是纯拼音，<c>null</c> 是混输。
    /// 换档等于换了一套编码规则，手上的半截编码要丢掉。
    /// </summary>
    public CandidateSource? ActiveSource
    {
        get => _activeSource;
        set
        {
            if (_activeSource == value)
            {
                return;
            }

            _activeSource = value;
            _active = [.. _tables.Where(t => value is null || t.Source == value)];
            _maxLength = _active.Length == 0 ? 0 : _active.Max(t => t.MaxCodeLength);
            Clear();
        }
    }

    /// <summary>
    /// 一次交给候选窗显示的词条数。候选靠 1–9 数字键选，所以上限就是 9；
    /// 改档位时当前页夹回可用范围，免得停在一页不存在的位置上。
    /// </summary>
    public int PageSize
    {
        get => _pageSize;
        set
        {
            var size = Math.Clamp(value, 1, 9);
            if (size == _pageSize)
            {
                return;
            }

            _pageSize = size;
            ShowPage(_matches.Count == 0 ? 0 : Math.Min(_pageIndex, Pages - 1));
        }
    }

    /// <summary>
    /// 五笔那一套词序规则，只下发给五笔码表。设置界面保存后换一次，下一次查候选就走新次序；
    /// 和拼音那一套各记各的，同码也不互相影响。
    /// </summary>
    public IReadOnlyList<WordOrder> WubiWordOrders
    {
        get => _ordersBySource[(int)CandidateSource.Wubi];
        set => PushOrders(CandidateSource.Wubi, value);
    }

    /// <summary>拼音那一套词序规则，只下发给拼音码表。</summary>
    public IReadOnlyList<WordOrder> PinyinWordOrders
    {
        get => _ordersBySource[(int)CandidateSource.Pinyin];
        set => PushOrders(CandidateSource.Pinyin, value);
    }

    private void PushOrders(CandidateSource source, IReadOnlyList<WordOrder>? rules)
    {
        var kept = rules ?? [];
        _ordersBySource[(int)source] = kept;
        foreach (var table in _bySource[(int)source])
        {
            table.WordOrders = kept;
        }
    }

    /// <summary>
    /// 照指定那一侧的码表和规则查一遍候选，供设置界面预览次序；只看 <paramref name="source"/> 那一侧，
    /// 所以五笔那一栏列不出拼音的词，反过也一样。编码不合形或超出那一侧的码长就是空表，且不动手上的半截编码。
    /// </summary>
    public IReadOnlyList<Candidate> Peek(string? code, CandidateSource source)
    {
        var prefix = WordOrder.CodeKey(code);
        var tables = _bySource[(int)source];
        return prefix.Length == 0 || prefix.Length > MaxCodeLength(tables) ? [] : Query(prefix, tables);
    }

    private static int MaxCodeLength(CodeTable[] tables) => tables.Length == 0 ? 0 : tables.Max(t => t.MaxCodeLength);

    public string Buffer => _buffer;

    public IReadOnlyList<Candidate> Candidates => _candidates;

    /// <summary>当前页码，从 1 开始，直接给候选窗显示。</summary>
    public int Page => _pageIndex + 1;

    /// <summary>缓存里一共有几页。</summary>
    public int Pages => (_matches.Count + PageSize - 1) / PageSize;

    public bool IsComposing => _buffer.Length > 0;

    public bool IsBufferFull => _buffer.Length == _maxLength;

    public KeyResult Press(char key)
    {
        var letter = char.ToLowerInvariant(key);
        if (letter is < 'a' or > 'z')
        {
            return Result(KeyStatus.Ignored);
        }

        // 码长已满还继续敲，就当作重新起组，不再往上追加。
        var next = IsBufferFull ? letter.ToString() : _buffer + letter;
        var matches = Query(next, _active);
        if (matches.Count == 0)
        {
            return Result(KeyStatus.NoMatch);
        }

        _buffer = next;
        _matches = matches;
        ShowPage(0);

        // 唯一且正好是全码命中才不必等空格，但四码不算：四码一律要按空格确认。
        // 看的是整段命中数而不是当前页条数，否则一页只剩一条就会把抢上屏带回来。
        var autoCommit = _matches.Count == 1 && _matches[0].Code == next
            && next.Length < AutoCommitCodeLimit;
        return Result(KeyStatus.Updated, autoCommit: autoCommit);
    }

    public KeyResult PressBackspace()
    {
        if (_buffer.Length == 0)
        {
            return Result(KeyStatus.Ignored);
        }

        _buffer = _buffer[..^1];
        _matches = _buffer.Length == 0 ? [] : Query(_buffer, _active);
        ShowPage(0);
        return Result(KeyStatus.Updated);
    }

    public KeyResult SelectAt(int index)
    {
        if (!IsComposing || (uint)index >= (uint)_candidates.Count)
        {
            return Result(KeyStatus.Ignored);
        }

        return Commit(_candidates[index]);
    }

    public KeyResult SelectFirst() => SelectAt(0);

    public KeyResult PressEscape()
    {
        Clear();
        return Result(KeyStatus.Updated);
    }

    /// <summary>往后翻一页；已经在最后一页就不动。</summary>
    public bool NextPage()
    {
        if (!IsComposing || _pageIndex + 1 >= Pages)
        {
            return false;
        }

        ShowPage(_pageIndex + 1);
        return true;
    }

    /// <summary>往前翻一页；和下一页一样，边界外不动。</summary>
    public bool PrevPage()
    {
        if (!IsComposing || _pageIndex == 0)
        {
            return false;
        }

        ShowPage(_pageIndex - 1);
        return true;
    }

    public void Clear()
    {
        _buffer = "";
        _matches = [];
        ShowPage(0);
    }

    private void ShowPage(int index)
    {
        _pageIndex = index;
        var from = index * PageSize;
        _candidates = from >= _matches.Count
            ? []
            : [.. _matches.Skip(from).Take(Math.Min(PageSize, _matches.Count - from))];
    }

    /// <summary>
    /// 按码表顺序取候选，同一词条只留第一次出现。混输时前面的码表只出第一页那半页
    /// （9 条一页时五笔 5 条），用光就封顶，之后整列都是拼音——用户原话是
    /// 「五笔只做 5 个候选，往后全是拼音」；纯档只挂一套表，全量往下翻。
    /// 第一页没占满的名额顺延给后面的表，所以第一页不会被五笔的上千条同前缀词条占满。
    /// </summary>
    private IReadOnlyList<Candidate> Query(string prefix, CodeTable[] tables)
    {
        if (tables.Length == 0)
        {
            return [];
        }

        // 至少一百条，取整到整页：页大小调小时页数多几页，能翻到的条数不缩水。
        var budget = (MinCachedCandidates + PageSize - 1) / PageSize * PageSize;
        var streams = new IReadOnlyList<Candidate>[tables.Length];
        for (var t = 0; t < tables.Length; t++)
        {
            streams[t] = tables[t].Query(prefix, budget);
        }

        // 第一页保底半页给前面的码表（9 条一页时五笔 5 条），整次查询就这么多，用光封顶；
        // 最后一套码表拿走每页剩下的名额，所以第 2 页起全是拼音。
        var quota = Math.Max(1, (PageSize + tables.Length - 1) / tables.Length);
        var served = new int[tables.Length];
        var cursor = new int[tables.Length];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<Candidate>(budget);

        while (result.Count < budget)
        {
            var before = result.Count;
            for (var t = 0; t < tables.Length && result.Count - before < PageSize; t++)
            {
                var room = PageSize - (result.Count - before);
                if (t < tables.Length - 1)
                {
                    room = Math.Min(room, quota - served[t]);
                }

                while (room > 0 && cursor[t] < streams[t].Count)
                {
                    var candidate = streams[t][cursor[t]++];
                    if (seen.Add(candidate.Text))
                    {
                        result.Add(candidate);
                        served[t]++;
                        room--;
                    }
                }
            }

            // 各套码表都取空了，就没有下一页。
            if (result.Count == before)
            {
                break;
            }
        }

        // 只有一套码表时不重排：码表自己在 Query 里已经按本表规则排过一遍，合流之后还是同一条流，
        // 再来一遍是纯粹重复劳动（而且每次查询都要过一遍全部缓存候选）。
        return tables.Length == 1 ? result : OrderAcrossSources(result, prefix);
    }

    /// <summary>
    /// 合流之后两套规则各自只管自己那一侧来的候选：混输时拼音置顶的词才会排到五笔那一串前面，
    /// 五笔的规则也碰不到拼音的候选。各套码表内部早先已经按自己的规则提过一遍，这里管的是跨表先后。
    /// </summary>
    private IReadOnlyList<Candidate> OrderAcrossSources(IReadOnlyList<Candidate> merged, string prefix)
    {
        var wubiOrdered = WordOrder.Apply(merged, _ordersBySource[(int)CandidateSource.Wubi], prefix, CandidateSource.Wubi);
        return WordOrder.Apply(wubiOrdered, _ordersBySource[(int)CandidateSource.Pinyin], prefix, CandidateSource.Pinyin);
    }

    private KeyResult Commit(Candidate candidate)
    {
        Clear();
        return new KeyResult(KeyStatus.Committed, candidate.Text, "", [], false);
    }

    private KeyResult Result(KeyStatus status, bool autoCommit = false) =>
        new(status, "", _buffer, _candidates, autoCommit);
}
