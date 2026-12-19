using System.Drawing;

namespace BobIme.Shell.Interop;

/// <summary>
/// 把一次「问光标」放到专用后台线程上跑。跨进程的 UIA 调用遇上目标程序忙能卡上几秒，
/// 留在 UI 线程上会把低级键盘钩子的回调拖过系统的 LowLevelHooksTimeout，钩子会被静默摘掉；
/// 所以 UI 线程只等一小段：等到了直接用，等不到就先兜底，结果晚到了再走回调
/// （在后台线程上，回调方自己转回 UI 线程）。
/// 没开工的旧查询直接被新查询顶掉；正在跑的那一个卡着时，后面的查询排着等它回来。
/// </summary>
internal sealed class CaretProbe
{
    private sealed class Request
    {
        public Action<bool, Point>? Late;
        public readonly ManualResetEventSlim Done = new(false);
        public bool Finished;
        public bool WaiterGone;
        public bool Found;
        public Point Position;
    }

    private readonly object _gate = new();
    private readonly Func<(bool Found, Point Position)> _lookup;
    private readonly int _waitMs;
    private Request? _queued;
    private Thread? _thread;

    public CaretProbe(Func<(bool Found, Point Position)> lookup, int waitMs)
    {
        _lookup = lookup;
        _waitMs = waitMs;
    }

    /// <summary>
    /// 要一次光标位置。等到了返回 <c>true</c>：<paramref name="found"/> 说有没有取到，<paramref name="position"/> 是点；
    /// 等不到返回 <c>false</c>——这次查询不作废，晚到的结果走 <paramref name="late"/>，两条路只走一条。
    /// </summary>
    public bool TryGet(out bool found, out Point position, Action<bool, Point>? late = null)
    {
        EnsureThread();
        var request = new Request { Late = late };
        lock (_gate)
        {
            _queued = request;
            Monitor.Pulse(_gate);
        }

        if (request.Done.Wait(_waitMs))
        {
            found = request.Found;
            position = request.Position;
            return true;
        }

        lock (_gate)
        {
            if (request.Finished)
            {
                found = request.Found;
                position = request.Position;
                return true;
            }

            request.WaiterGone = true;
        }

        found = false;
        position = default;
        return false;
    }

    private void EnsureThread()
    {
        lock (_gate)
        {
            if (_thread is not null)
            {
                return;
            }

            var thread = new Thread(Loop) { IsBackground = true, Name = "BobIme caret probe" };
            // UIA 客户端从 MTA 线程调没问题；这条线程和焦点探针同属进程唯一的 MTA，共用的 UIA 客户端直接调。
            thread.SetApartmentState(ApartmentState.MTA);
            _thread = thread;
            thread.Start();
        }
    }

    private void Loop()
    {
        while (true)
        {
            Request request;
            lock (_gate)
            {
                while (_queued is null)
                {
                    Monitor.Wait(_gate);
                }

                request = _queued;
                _queued = null;
            }

            bool found;
            Point position;
            try
            {
                (found, position) = _lookup();
            }
            catch
            {
                // 查询自己炸了只当这次没取到；工作线程得活着接后面的查询。
                found = false;
                position = default;
            }

            Action<bool, Point>? late = null;
            lock (_gate)
            {
                request.Found = found;
                request.Position = position;
                request.Finished = true;
                if (request.WaiterGone)
                {
                    late = request.Late;
                }

                request.Done.Set();
            }

            late?.Invoke(found, position);
        }
    }
}
