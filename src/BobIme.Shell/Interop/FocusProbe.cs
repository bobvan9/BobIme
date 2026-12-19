namespace BobIme.Shell.Interop;

/// <summary>
/// 一次焦点询问的答案：判定、读到的控件类型（焦点元素带 TextPattern 时不再多问一次控件类型）、耗时毫秒。
/// 只给排查日志用，不影响判定本身。
/// </summary>
internal readonly record struct FocusAnswer(FocusVerdict Verdict, int? ControlType, bool HasTextPattern, long ElapsedMs);

/// <summary>
/// 把一次「问 UIA 当前焦点能不能收文本」放到专用后台线程上跑。理由和 <see cref="CaretProbe"/> 一样：
/// 跨进程 UIA 遇上目标程序忙会卡住，不能留在 UI 线程上。这里不需要当场等结果——
/// 闸门默认放行，答案回来再改；没开工的旧查询直接被新查询顶掉。
/// 工作线程一单跑超过 <see cref="HungMs"/> 还没回来就算卡住，下一单另起一条线程接手
/// （旧线程回来发现代号不是自己的就退出，同时最多 <see cref="MaxWorkers"/> 条），
/// 免得一条卡死在目标进程的 UIA 调用把后面的焦点判定全堵死。
/// 回调在后台 MTA 线程上触发，调用方自己转回 UI 线程并核对前台代数。
/// </summary>
internal sealed class FocusProbe
{
    /// <summary>一单跑超过这么久还没回来就算卡住，可以换一条线程接手。</summary>
    internal const long HungMs = 1500;

    /// <summary>同时存活的 worker 上限：卡住的都还没回来时别无限加线程。</summary>
    internal const int MaxWorkers = 3;

    private readonly Func<FocusAnswer> _classify;
    private readonly long _hungMs;
    private readonly object _gate = new();
    private Action<FocusAnswer>? _queued;
    private int _generation;
    private int _liveWorkers;
    private long _busySince;

    public FocusProbe() : this(Classify, HungMs)
    {
    }

    internal FocusProbe(Func<FocusAnswer> classify, long hungMs = HungMs)
    {
        _classify = classify;
        _hungMs = hungMs;
    }

    /// <summary>排查日志出口（可选）：换线程接手时记一行。回调在锁外触发。</summary>
    internal Action<string>? Trace { get; set; }

    /// <summary>要一次焦点判定；<paramref name="reply"/> 在后台线程上收到结果。</summary>
    public void Request(Action<FocusAnswer> reply)
    {
        string trace = "";
        lock (_gate)
        {
            _queued = reply;
            var now = Environment.TickCount64;
            if (_generation == 0)
            {
                StartWorkerLocked();
            }
            else if (_busySince != 0 && now - _busySince >= _hungMs && _liveWorkers < MaxWorkers)
            {
                trace = $"焦点探针：第 {_generation} 条线程一单跑了 {now - _busySince} ms 没回来，另起线程接手";
                StartWorkerLocked();
            }

            Monitor.PulseAll(_gate);
        }

        if (trace.Length > 0)
        {
            Trace?.Invoke(trace);
        }
    }

    private void StartWorkerLocked()
    {
        var generation = ++_generation;
        _busySince = 0;
        _liveWorkers++;
        var thread = new Thread(() => Loop(generation)) { IsBackground = true, Name = "BobIme focus probe" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    private static FocusAnswer Classify()
    {
        if (Uia.FocusedElement() is not { } element)
        {
            return new FocusAnswer(FocusVerdict.Unknown, null, false, 0);
        }

        if (Uia.TextPatternOf(element) is not null)
        {
            return new FocusAnswer(FocusVerdict.Allow, null, true, 0);
        }

        var controlType = Uia.ControlTypeOf(element);
        return new FocusAnswer(FocusGate.Verdict(controlType, hasTextPattern: false), controlType, false, 0);
    }

    private void Loop(int generation)
    {
        try
        {
            while (true)
            {
                Action<FocusAnswer> reply;
                lock (_gate)
                {
                    while (true)
                    {
                        if (generation != _generation)
                        {
                            return;
                        }

                        if (_queued is not null)
                        {
                            break;
                        }

                        Monitor.Wait(_gate);
                    }

                    reply = _queued!;
                    _queued = null;
                    _busySince = Environment.TickCount64;
                }

                var started = Environment.TickCount64;
                FocusAnswer answer;
                try
                {
                    answer = _classify() with { ElapsedMs = Environment.TickCount64 - started };
                }
                catch
                {
                    // 查询自己炸了只当问不出来；工作线程得活着接后面的查询。
                    answer = new FocusAnswer(FocusVerdict.Unknown, null, false, Environment.TickCount64 - started);
                }

                lock (_gate)
                {
                    if (generation != _generation)
                    {
                        // 卡住期间已经有新线程接手了：这一单的答案太旧，不再报，这条线程退休。
                        return;
                    }

                    _busySince = 0;
                }

                try
                {
                    reply(answer);
                }
                catch
                {
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _liveWorkers--;
            }
        }
    }
}
