namespace BobIme.Shell.Interop;

/// <summary>
/// 把一次「问 UIA 当前焦点能不能收文本」放到专用后台线程上跑。理由和 <see cref="CaretProbe"/> 一样：
/// 跨进程 UIA 遇上目标程序忙会卡住，不能留在 UI 线程上。这里不需要当场等结果——
/// 闸门默认放行，答案回来再改；没开工的旧查询直接被新查询顶掉，正在跑的那一个卡着时后面的排队等它。
/// 回调在后台 MTA 线程上触发，调用方自己转回 UI 线程并核对前台代数。
/// </summary>
internal sealed class FocusProbe
{
    private readonly object _gate = new();
    private Action<FocusVerdict>? _queued;
    private Thread? _thread;

    /// <summary>要一次焦点判定；<paramref name="reply"/> 在后台线程上收到结果。</summary>
    public void Request(Action<FocusVerdict> reply)
    {
        EnsureThread();
        lock (_gate)
        {
            _queued = reply;
            Monitor.Pulse(_gate);
        }
    }

    private void EnsureThread()
    {
        lock (_gate)
        {
            if (_thread is not null)
            {
                return;
            }

            var thread = new Thread(Loop) { IsBackground = true, Name = "BobIme focus probe" };
            thread.SetApartmentState(ApartmentState.MTA);
            _thread = thread;
            thread.Start();
        }
    }

    private static FocusVerdict Classify()
    {
        if (Uia.FocusedElement() is not { } element)
        {
            return FocusVerdict.Unknown;
        }

        if (Uia.TextPatternOf(element) is not null)
        {
            return FocusVerdict.Allow;
        }

        return FocusGate.Verdict(Uia.ControlTypeOf(element), hasTextPattern: false);
    }

    private void Loop()
    {
        while (true)
        {
            Action<FocusVerdict> reply;
            lock (_gate)
            {
                while (_queued is null)
                {
                    Monitor.Wait(_gate);
                }

                reply = _queued;
                _queued = null;
            }

            FocusVerdict verdict;
            try
            {
                verdict = Classify();
            }
            catch
            {
                // 查询自己炸了只当问不出来；工作线程得活着接后面的查询。
                verdict = FocusVerdict.Unknown;
            }

            try
            {
                reply(verdict);
            }
            catch
            {
            }
        }
    }
}
