using BobIme.Shell.Interop;

namespace BobIme.Shell;

/// <summary>连续单敲凑满的一轮：敲了几下、相邻间隔各多少毫秒。</summary>
internal readonly record struct TapBurst(int Taps, IReadOnlyList<long> GapsMs);

/// <summary>
/// 连续单敲检测：用户反复单敲中英切换键（默认左 Shift），十有八九是输入法卡住了切不回来，
/// 这时候该采集现场。相邻间隔都不超过 <see cref="MaxGapMs"/> 连续 <see cref="TapsToTrigger"/> 下算一轮，
/// 一轮只报一次；报完冷却 <see cref="CooldownMs"/>，免得一直按把日志刷满。
/// </summary>
internal sealed class TapBurstDetector
{
    internal const int TapsToTrigger = 3;
    internal const long MaxGapMs = 1500;
    internal const long CooldownMs = 15_000;

    private int _count;
    private long _lastTapMs;
    private long? _firedAtMs;
    private readonly List<long> _gaps = [];

    public int TapsInStreak => _count;

    /// <summary>记一次单敲；凑满一轮返回这一轮的敲击次数和相邻间隔，否则返回 null。</summary>
    public TapBurst? AddTap(long nowMs)
    {
        if (_firedAtMs is { } fired && nowMs - fired < CooldownMs)
        {
            return null;
        }

        if (_count > 0)
        {
            var gap = nowMs - _lastTapMs;
            if (gap > MaxGapMs)
            {
                _count = 0;
                _gaps.Clear();
            }
            else
            {
                _gaps.Add(gap);
            }
        }

        _count++;
        _lastTapMs = nowMs;
        if (_count < TapsToTrigger)
        {
            return null;
        }

        var burst = new TapBurst(_count, [.. _gaps]);
        _count = 0;
        _gaps.Clear();
        _firedAtMs = nowMs;
        return burst;
    }

    public void Reset()
    {
        _count = 0;
        _gaps.Clear();
        _firedAtMs = null;
    }
}

/// <summary>轮询看到的一次「钩子没收到」的切档键按下抬起。</summary>
internal readonly record struct SilentTap(
    long HeldMs, long? HookSawTapKeyAgeMs, bool HookLastWasUp, TapBurst? Burst);

/// <summary>
/// 钩子活性兜底：低级键盘钩子被系统静默摘掉或不再回调时，钩子里的单敲判定永远不会响，
/// 连续按切换键也触发不了那边那条检测。这里由定时器按固定间隔读物理键态（GetAsyncKeyState），
/// 看到切换键确实按下又抬起了、钩子却很久没收到过这个键（或只收到按下没收到抬起），就当作「钩子哑了」记一条，
/// 并按同一套连续单敲规则触发诊断快照。组合键形态的切换键用 <see cref="ForCombo"/> 造，证据换成钩子最近有没有收到过按键。
/// 只用于排查，不参与任何输入处理。
/// </summary>
internal sealed class TapKeyPoller
{
    internal const int IntervalMs = 50;

    /// <summary>按下超过这么久不算单敲（按住 Shift 打大写、长按修饰键）。</summary>
    internal const long MaxHoldMs = 800;

    /// <summary>抬起时钩子最近一次收到这个键超过这么久没更新，才怀疑钩子没收到这次按键。</summary>
    internal const long HookSilentMs = 500;

    private readonly Func<long> _hookLastTapKeyTick;
    private readonly Func<bool> _hookLastTapKeyWasUp;
    private readonly TapBurstDetector _burst = new();
    private uint _vk;
    private bool _down;
    private long _downAt;

    public TapKeyPoller(Func<long> hookLastTapKeyTick, Func<bool> hookLastTapKeyWasUp)
    {
        _hookLastTapKeyTick = hookLastTapKeyTick;
        _hookLastTapKeyWasUp = hookLastTapKeyWasUp;
    }

    /// <summary>
    /// 组合键形态的切换键用：钩子那边没有单敲抬起记录，证据换成「最近收到过任何按键」（<c>LastEventTick</c>）。
    /// 钩子还在收键说明 OnKeyDown 那一路已经记过这次按下，这里不重复计数；钩子哑了才由这里兜底。
    /// </summary>
    public static TapKeyPoller ForCombo(Func<long> hookLastEventTick) =>
        new(hookLastEventTick, static () => true);

    /// <summary>喂一次轮询采样；钩子没收到这次按下抬起时返回一条记录，否则返回 null。</summary>
    public SilentTap? Observe(long nowMs, uint vk, bool isDown)
    {
        if (vk != _vk)
        {
            _vk = vk;
            _down = false;
        }

        if (vk == 0)
        {
            return null;
        }

        if (isDown)
        {
            if (!_down)
            {
                _down = true;
                _downAt = nowMs;
            }

            return null;
        }

        if (!_down)
        {
            return null;
        }

        _down = false;
        var held = nowMs - _downAt;
        if (held > MaxHoldMs)
        {
            return null;
        }

        var seenAt = _hookLastTapKeyTick();
        if (seenAt != 0 && nowMs - seenAt < HookSilentMs && _hookLastTapKeyWasUp())
        {
            return null;
        }

        return new SilentTap(
            held, seenAt == 0 ? null : nowMs - seenAt, _hookLastTapKeyWasUp(), _burst.AddTap(nowMs));
    }

    /// <summary>换个环境（锁屏、换了绑定）后重新开始数，别把上一段的状态带进来。</summary>
    public void Reset()
    {
        _vk = 0;
        _down = false;
        _burst.Reset();
    }
}

/// <summary>最近若干条输入排查日志的内存副本（环形缓冲），采集卡住快照时一起倒出来，省得用户翻整份日志。</summary>
internal sealed class RecentEvents
{
    private readonly Queue<(DateTime At, string Message)> _items = new();

    public RecentEvents(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        Capacity = capacity;
    }

    public int Capacity { get; }

    public void Add(DateTime at, string message)
    {
        if (_items.Count == Capacity)
        {
            _items.Dequeue();
        }

        _items.Enqueue((at, message));
    }

    /// <summary>从旧到新的副本。</summary>
    public IReadOnlyList<(DateTime At, string Message)> Snapshot() => _items.ToArray();
}

/// <summary>输入排查日志里的状态文字：修饰键账本和物理键态的对照、键名、耗时，都做成纯函数好单测。</summary>
internal static class InputDiagnostics
{
    /// <summary>账本里可能出现的修饰键（含 Win 键），左右分开列；顺序就是日志里的顺序。</summary>
    private static readonly (uint Vk, string Name)[] PhysicalModifiers =
    [
        (0xA0, "左 Shift"),
        (0xA1, "右 Shift"),
        (0xA2, "左 Ctrl"),
        (0xA3, "右 Ctrl"),
        (0xA4, "左 Alt"),
        (0xA5, "右 Alt"),
        (Native.VK_LWIN, "左 Win"),
        (Native.VK_RWIN, "右 Win"),
    ];

    public static string YesNo(bool value) => value ? "是" : "否";

    /// <summary>物理键此刻是不是按着（GetAsyncKeyState 最高位）；只用于排查快照。</summary>
    public static bool IsPhysicallyDown(uint vk) => (Native.GetAsyncKeyState((int)vk) & 0x8000) != 0;

    public static string DescribeKey(uint vk) => vk switch
    {
        >= 'A' and <= 'Z' => ((char)vk).ToString(),
        >= '0' and <= '9' => ((char)vk).ToString(),
        >= 0x70 and <= 0x7B => $"F{vk - 0x70 + 1}",
        _ => KeyTable.Display(vk),
    };

    public static string DescribeVks(IEnumerable<uint> vks)
    {
        var names = vks.Select(DescribeKey).ToList();
        return names.Count == 0 ? "无" : string.Join("、", names);
    }

    public static string DescribePhysicalModifiers(Func<uint, bool> physicalDown)
    {
        var down = PhysicalModifiers.Where(m => physicalDown(m.Vk)).Select(m => m.Name).ToList();
        return down.Count == 0 ? "无" : string.Join("、", down);
    }

    /// <summary>组合键要求的修饰键（左右不分）此刻物理上是不是正好都按着，多余的修饰键按着不算匹配。</summary>
    public static bool ModifiersMatchPhysical(KeyBinding binding, Func<uint, bool> physicalDown)
    {
        var ctrl = physicalDown(0xA2) || physicalDown(0xA3);
        var alt = physicalDown(0xA4) || physicalDown(0xA5);
        var shift = physicalDown(0xA0) || physicalDown(0xA1);
        return ctrl == binding.Ctrl && alt == binding.Alt && shift == binding.Shift;
    }

    public static bool ModifiersMatchPhysical(KeyBinding binding) =>
        ModifiersMatchPhysical(binding, IsPhysicallyDown);

    /// <summary>
    /// 把钩子的修饰键账本（<c>_downModifiers</c>）和 GetAsyncKeyState 读到的物理键态并排写出来。
    /// 账本里有、物理却没按着，多半是那次抬起丢了——账本一直留着「还按着」，之后打字全被当成组合键放走，
    /// 看着就是「只能打英文、按 Shift 也切不回来」。反过来物理按着账本没有，说明那次按下没进账本。
    /// </summary>
    public static string DescribeModifierLedger(IReadOnlyCollection<uint> ledger, Func<uint, bool> physicalDown)
    {
        var text = $"账本={DescribeVks(ledger)}；物理按下={DescribePhysicalModifiers(physicalDown)}";
        var stale = ledger.Where(vk => !PhysicalCandidates(vk).Any(physicalDown)).Select(DescribeKey).ToList();
        if (stale.Count > 0)
        {
            text += $"；账本里有但物理没按着：{string.Join("、", stale)}（抬起多半丢了）";
        }

        var covered = ledger.SelectMany(PhysicalCandidates).ToHashSet();
        var missing = PhysicalModifiers
            .Where(m => physicalDown(m.Vk) && !covered.Contains(m.Vk))
            .Select(m => m.Name)
            .ToList();
        if (missing.Count > 0)
        {
            text += $"；物理按着但账本没有：{string.Join("、", missing)}";
        }

        return text;
    }

    /// <summary>账本里通用 VK_SHIFT/CONTROL/MENU 对应左右两个物理键；左右分开的键直接一一对应。</summary>
    private static uint[] PhysicalCandidates(uint vk) => vk switch
    {
        Native.VK_SHIFT => [0xA0, 0xA1],
        Native.VK_CONTROL => [0xA2, 0xA3],
        Native.VK_MENU => [0xA4, 0xA5],
        _ => [vk],
    };
}
