using System.Diagnostics;
using System.Drawing;
using BobIme.Shell.Interop;

namespace BobIme.Core.Tests;

/// <summary>UIA 光标查询的后台探针：快就当场给、慢就超时兜底、晚到的结果只走回调一条路。</summary>
public class CaretProbeTests
{
    private static readonly Point Hit = new(120, 340);

    [Fact]
    public void Fast_lookup_returns_result_without_late_callback()
    {
        var probe = new CaretProbe(() => (true, Hit), 1000);
        var late = 0;

        var completed = probe.TryGet(out var found, out var position, (_, _) => Interlocked.Increment(ref late));

        Assert.True(completed);
        Assert.True(found);
        Assert.Equal(Hit, position);
        Thread.Sleep(80);
        Assert.Equal(0, Volatile.Read(ref late));
    }

    [Fact]
    public void Miss_completes_with_found_false()
    {
        var probe = new CaretProbe(() => (false, default), 1000);

        var completed = probe.TryGet(out var found, out var position);

        Assert.True(completed);
        Assert.False(found);
        Assert.Equal(default, position);
    }

    [Fact]
    public void Slow_lookup_times_out_then_late_callback_delivers_once()
    {
        var gate = new ManualResetEventSlim(false);
        var lateCalled = new ManualResetEventSlim(false);
        var lateCount = 0;
        var lateFound = false;
        var latePosition = default(Point);
        var probe = new CaretProbe(
            () =>
            {
                gate.Wait(5000);
                return (true, Hit);
            },
            40);

        var watch = Stopwatch.StartNew();
        var completed = probe.TryGet(out _, out _, (found, position) =>
        {
            lateFound = found;
            latePosition = position;
            Interlocked.Increment(ref lateCount);
            lateCalled.Set();
        });
        watch.Stop();

        Assert.False(completed);
        Assert.True(watch.ElapsedMilliseconds < 1000, $"等了 {watch.ElapsedMilliseconds} ms，没按超时放行");
        Assert.False(lateCalled.IsSet);

        gate.Set();
        Assert.True(lateCalled.Wait(5000));
        Assert.True(lateFound);
        Assert.Equal(Hit, latePosition);
        Thread.Sleep(80);
        Assert.Equal(1, Volatile.Read(ref lateCount));
    }

    [Fact]
    public void Throwing_lookup_counts_as_not_found_and_worker_keeps_going()
    {
        var runs = 0;
        var probe = new CaretProbe(
            () =>
            {
                if (Interlocked.Increment(ref runs) == 1)
                {
                    throw new InvalidOperationException("boom");
                }

                return (true, Hit);
            },
            1000);

        Assert.True(probe.TryGet(out var found, out _));
        Assert.False(found);
        Assert.True(probe.TryGet(out found, out var position));
        Assert.True(found);
        Assert.Equal(Hit, position);
    }

    [Fact]
    public void Newest_query_supersedes_queued_one_while_worker_is_stuck()
    {
        var gate = new ManualResetEventSlim(false);
        var runs = 0;
        var probe = new CaretProbe(
            () =>
            {
                Interlocked.Increment(ref runs);
                gate.Wait(5000);
                return (true, Hit);
            },
            30);

        Assert.False(probe.TryGet(out _, out _)); // 第一单被 worker 拿走、卡在查询里
        Assert.False(probe.TryGet(out _, out _)); // 第二单排着队
        Assert.False(probe.TryGet(out _, out _)); // 第三单把第二单顶掉
        gate.Set();

        var watch = Stopwatch.StartNew();
        while (Volatile.Read(ref runs) < 2 && watch.ElapsedMilliseconds < 5000)
        {
            Thread.Sleep(20);
        }

        Assert.Equal(2, Volatile.Read(ref runs));
    }
}
