using System.Diagnostics;
using BobIme.Shell.Interop;

namespace BobIme.Core.Tests;

/// <summary>
/// UIA 焦点询问的后台探针：答案带回判定、控件类型与耗时；查询炸了只算问不出来且线程接着干活；
/// 没开工的旧查询被新查询顶掉；一单卡太久时另起线程接手，旧线程的晚到答案不再上报。
/// </summary>
public class FocusProbeTests
{
    private static FocusAnswer Allow() => new(FocusVerdict.Allow, null, true, 0);

    private static FocusAnswer Block(int controlType) => new(FocusVerdict.Block, controlType, false, 0);

    [Fact]
    public void Answer_carries_verdict_control_type_and_elapsed()
    {
        var probe = new FocusProbe(() => Block(50000), 1000);
        var done = new ManualResetEventSlim(false);
        var got = default(FocusAnswer);

        probe.Request(answer =>
        {
            got = answer;
            done.Set();
        });

        Assert.True(done.Wait(5000));
        Assert.Equal(FocusVerdict.Block, got.Verdict);
        Assert.Equal(50000, got.ControlType);
        Assert.False(got.HasTextPattern);
        Assert.True(got.ElapsedMs >= 0);
    }

    [Fact]
    public void Throwing_lookup_reports_unknown_and_worker_keeps_going()
    {
        var runs = 0;
        var probe = new FocusProbe(
            () =>
            {
                if (Interlocked.Increment(ref runs) == 1)
                {
                    throw new InvalidOperationException("boom");
                }

                return Allow();
            },
            1000);

        var first = new ManualResetEventSlim(false);
        var firstAnswer = default(FocusAnswer);
        probe.Request(answer =>
        {
            firstAnswer = answer;
            first.Set();
        });
        Assert.True(first.Wait(5000));
        Assert.Equal(FocusVerdict.Unknown, firstAnswer.Verdict);
        Assert.Null(firstAnswer.ControlType);

        var second = new ManualResetEventSlim(false);
        var secondAnswer = default(FocusAnswer);
        probe.Request(answer =>
        {
            secondAnswer = answer;
            second.Set();
        });
        Assert.True(second.Wait(5000));
        Assert.Equal(FocusVerdict.Allow, secondAnswer.Verdict);
        Assert.True(secondAnswer.HasTextPattern);
    }

    [Fact]
    public void Newest_request_supersedes_queued_one_while_worker_is_stuck()
    {
        var gate = new ManualResetEventSlim(false);
        var firstStarted = new ManualResetEventSlim(false);
        var runs = 0;
        var probe = new FocusProbe(
            () =>
            {
                if (Interlocked.Increment(ref runs) == 1)
                {
                    firstStarted.Set();
                }

                gate.Wait(5000);
                return Allow();
            },
            60_000);

        probe.Request(_ => { }); // 第一单被 worker 拿走、卡在查询里
        Assert.True(firstStarted.Wait(5000));
        probe.Request(_ => { }); // 第二单排着队
        probe.Request(_ => { }); // 第三单把第二单顶掉
        gate.Set();

        var watch = Stopwatch.StartNew();
        while (Volatile.Read(ref runs) < 2 && watch.ElapsedMilliseconds < 5000)
        {
            Thread.Sleep(20);
        }

        Assert.Equal(2, Volatile.Read(ref runs));
    }

    [Fact]
    public void Stuck_worker_is_replaced_after_hung_timeout_and_stale_answer_is_dropped()
    {
        var stuck = new ManualResetEventSlim(false);
        var firstStarted = new ManualResetEventSlim(false);
        var runs = 0;
        var probe = new FocusProbe(
            () =>
            {
                if (Interlocked.Increment(ref runs) == 1)
                {
                    firstStarted.Set();
                    stuck.Wait(5000);
                    return Allow();
                }

                return Block(50000);
            },
            50);
        var traces = new List<string>();
        probe.Trace = traces.Add;

        var staleReply = 0;
        probe.Request(_ => Interlocked.Increment(ref staleReply));
        Assert.True(firstStarted.Wait(5000)); // 第一条线程卡在第一单里
        Thread.Sleep(120); // 超过 hungMs

        var done = new ManualResetEventSlim(false);
        var answer = default(FocusAnswer);
        probe.Request(a =>
        {
            answer = a;
            done.Set();
        });

        Assert.True(done.Wait(5000)); // 新线程接手，卡住的那条还在里面
        Assert.Equal(FocusVerdict.Block, answer.Verdict);
        Assert.Equal(50000, answer.ControlType);
        Assert.False(stuck.IsSet);
        Assert.Equal(0, Volatile.Read(ref staleReply));
        Assert.Single(traces);

        stuck.Set(); // 旧线程回来了：这一单太旧不再上报，自己退出
        Thread.Sleep(150);
        Assert.Equal(0, Volatile.Read(ref staleReply));
        Assert.Equal(2, Volatile.Read(ref runs));
    }

    [Fact]
    public void Worker_count_is_capped_while_all_workers_are_stuck()
    {
        var stuck = new ManualResetEventSlim(false);
        var runs = 0;
        var probe = new FocusProbe(
            () =>
            {
                Interlocked.Increment(ref runs);
                stuck.Wait(5000);
                return Allow();
            },
            30);

        probe.Request(_ => { });
        WaitForRuns(1);
        for (var expected = 2; expected <= 6; expected++)
        {
            Thread.Sleep(60); // 每一轮都等过 hungMs
            probe.Request(_ => { });
            WaitForRuns(Math.Min(expected, FocusProbe.MaxWorkers));
            Assert.Equal(Math.Min(expected, FocusProbe.MaxWorkers), Volatile.Read(ref runs));
        }

        stuck.Set();

        void WaitForRuns(int target)
        {
            var watch = Stopwatch.StartNew();
            while (Volatile.Read(ref runs) < target && watch.ElapsedMilliseconds < 2000)
            {
                Thread.Sleep(5);
            }
        }
    }
}
