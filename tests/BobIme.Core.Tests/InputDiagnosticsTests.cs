using System.Runtime.InteropServices;
using BobIme.Shell;
using BobIme.Shell.Interop;

namespace BobIme.Core.Tests;

/// <summary>连续单敲疑似卡住的诊断：爆发检测、物理键轮询、钩子内部状态、修饰键账本对照和快照批量写入。</summary>
public class InputDiagnosticsTests
{
    private const uint LShift = 0xA0;
    private const uint RShift = 0xA1;
    private const uint LCtrl = 0xA2;
    private const uint D = 0x44;
    private const uint Space = 0x20;

    // ---- 连续单敲检测 ----

    [Fact]
    public void Burst_TriggersOnThirdQuickTapWithGaps()
    {
        var detector = new TapBurstDetector();

        Assert.Null(detector.AddTap(1_000));
        Assert.Null(detector.AddTap(1_200));
        var burst = detector.AddTap(1_500);

        Assert.NotNull(burst);
        Assert.Equal(3, burst.Value.Taps);
        Assert.Equal([200L, 300L], burst.Value.GapsMs);
        Assert.Equal(0, detector.TapsInStreak);
    }

    [Fact]
    public void Burst_SlowGapRestartsStreakAndDropsOldGaps()
    {
        var detector = new TapBurstDetector();

        Assert.Null(detector.AddTap(1_000));
        Assert.Null(detector.AddTap(1_200));
        Assert.Null(detector.AddTap(3_000));
        Assert.Equal(1, detector.TapsInStreak);
        Assert.Null(detector.AddTap(3_100));
        var burst = detector.AddTap(3_250);

        Assert.NotNull(burst);
        Assert.Equal(3, burst.Value.Taps);
        Assert.Equal([100L, 150L], burst.Value.GapsMs);
    }

    [Fact]
    public void Burst_AfterFiringCoolsDownBeforeCountingAgain()
    {
        var detector = new TapBurstDetector();
        detector.AddTap(1_000);
        detector.AddTap(1_100);
        Assert.NotNull(detector.AddTap(1_200));

        Assert.Null(detector.AddTap(1_300));
        Assert.Null(detector.AddTap(1_400));
        Assert.Null(detector.AddTap(1_500));
        Assert.Equal(0, detector.TapsInStreak);

        var afterCooldown = 1_200 + TapBurstDetector.CooldownMs;
        Assert.Null(detector.AddTap(afterCooldown));
        Assert.Null(detector.AddTap(afterCooldown + 100));
        var burst = detector.AddTap(afterCooldown + 200);

        Assert.NotNull(burst);
        Assert.Equal([100L, 100L], burst.Value.GapsMs);
    }

    [Fact]
    public void Burst_ResetClearsStreakAndCooldown()
    {
        var detector = new TapBurstDetector();
        detector.AddTap(1_000);
        detector.AddTap(1_100);
        Assert.NotNull(detector.AddTap(1_200));

        detector.Reset();

        Assert.Equal(0, detector.TapsInStreak);
        Assert.Null(detector.AddTap(1_300));
        Assert.Null(detector.AddTap(1_400));
        Assert.NotNull(detector.AddTap(1_500));
    }

    // ---- 最近事件环形缓冲 ----

    [Fact]
    public void RecentEvents_KeepsNewestEntriesInOldToNewOrder()
    {
        var events = new RecentEvents(3);
        var t0 = new DateTime(2026, 12, 25, 9, 0, 0);
        events.Add(t0, "一");
        events.Add(t0.AddSeconds(1), "二");
        events.Add(t0.AddSeconds(2), "三");
        events.Add(t0.AddSeconds(3), "四");

        var snapshot = events.Snapshot();

        Assert.Equal(["二", "三", "四"], snapshot.Select(e => e.Message));
        Assert.Equal(t0.AddSeconds(1), snapshot[0].At);
        Assert.Equal(t0.AddSeconds(3), snapshot[2].At);
    }

    [Fact]
    public void RecentEvents_RejectsNonPositiveCapacity() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RecentEvents(0));

    // ---- 钩子活性轮询 ----

    [Fact]
    public void Poller_QuietWhenHookSawTheTapIncludingDownAndUp()
    {
        var seenAt = 0L;
        var wasUp = false;
        var poller = new TapKeyPoller(() => seenAt, () => wasUp);

        Assert.Null(poller.Observe(1_000, LShift, isDown: true));
        seenAt = 1_000;
        wasUp = false;
        Assert.Null(poller.Observe(1_050, LShift, isDown: true));
        seenAt = 1_078;
        wasUp = true;
        Assert.Null(poller.Observe(1_080, LShift, isDown: false));
    }

    [Fact]
    public void Poller_ReportsTapWhenHookNeverSawTheKey()
    {
        var poller = new TapKeyPoller(() => 0, () => false);

        Assert.Null(poller.Observe(1_000, LShift, isDown: true));
        var silent = poller.Observe(1_080, LShift, isDown: false);

        Assert.NotNull(silent);
        Assert.Equal(80, silent.Value.HeldMs);
        Assert.Null(silent.Value.HookSawTapKeyAgeMs);
        Assert.False(silent.Value.HookLastWasUp);
        Assert.Null(silent.Value.Burst);
    }

    [Fact]
    public void Poller_ReportsTapWhenHookOnlySawTheDown()
    {
        var poller = new TapKeyPoller(() => 1_000, () => false);

        Assert.Null(poller.Observe(1_000, LShift, isDown: true));
        var silent = poller.Observe(1_080, LShift, isDown: false);

        Assert.NotNull(silent);
        Assert.Equal(80, silent.Value.HookSawTapKeyAgeMs);
        Assert.False(silent.Value.HookLastWasUp);
    }

    [Fact]
    public void Poller_ReportsTapWhenTheHooksLastEventIsStale()
    {
        var poller = new TapKeyPoller(() => 100, () => true);

        Assert.Null(poller.Observe(1_000, LShift, isDown: true));
        var silent = poller.Observe(1_080, LShift, isDown: false);

        Assert.NotNull(silent);
        Assert.Equal(980, silent.Value.HookSawTapKeyAgeMs);
        Assert.True(silent.Value.HookLastWasUp);
    }

    [Fact]
    public void Poller_IgnoresLongHoldsSuchAsShiftCapitalization()
    {
        var poller = new TapKeyPoller(() => 0, () => false);

        Assert.Null(poller.Observe(1_000, LShift, isDown: true));
        Assert.Null(poller.Observe(1_801, LShift, isDown: false));
    }

    [Fact]
    public void Poller_ThirdSilentTapCarriesTheBurst()
    {
        var poller = new TapKeyPoller(() => 0, () => false);

        Assert.Null(poller.Observe(1_000, LShift, isDown: true));
        Assert.Null(poller.Observe(1_080, LShift, isDown: false)?.Burst);
        Assert.Null(poller.Observe(1_500, LShift, isDown: true));
        Assert.Null(poller.Observe(1_580, LShift, isDown: false)?.Burst);
        Assert.Null(poller.Observe(2_000, LShift, isDown: true));
        var third = poller.Observe(2_080, LShift, isDown: false);

        Assert.NotNull(third);
        var burst = third.Value.Burst;
        Assert.NotNull(burst);
        Assert.Equal(3, burst.Value.Taps);
        Assert.Equal([500L, 500L], burst.Value.GapsMs);
    }

    [Fact]
    public void Poller_KeyChangeWhileHeldResetsWithoutReporting()
    {
        var poller = new TapKeyPoller(() => 0, () => false);

        Assert.Null(poller.Observe(1_000, LShift, isDown: true));
        Assert.Null(poller.Observe(1_080, RShift, isDown: false));
        Assert.Null(poller.Observe(1_200, RShift, isDown: false));
    }

    [Fact]
    public void Poller_ResetForgetsHeldKey()
    {
        var poller = new TapKeyPoller(() => 0, () => false);

        poller.Observe(1_000, LShift, isDown: true);
        poller.Reset();

        Assert.Null(poller.Observe(1_080, LShift, isDown: false));
    }

    // ---- 组合键形态的切换键 ----

    [Fact]
    public void ModifiersMatchPhysical_RequiresExactlyTheBoundModifiers()
    {
        var ctrlSpace = KeyBinding.Combo(Space, ctrl: true);

        Assert.True(InputDiagnostics.ModifiersMatchPhysical(ctrlSpace, vk => vk == LCtrl));
        Assert.True(InputDiagnostics.ModifiersMatchPhysical(ctrlSpace, vk => vk == 0xA3));
        Assert.False(InputDiagnostics.ModifiersMatchPhysical(ctrlSpace, _ => false));
        Assert.False(InputDiagnostics.ModifiersMatchPhysical(ctrlSpace, vk => vk is LCtrl or LShift));

        var ctrlShiftDot = KeyBinding.Combo(0xBE, ctrl: true, shift: true);
        Assert.True(InputDiagnostics.ModifiersMatchPhysical(ctrlShiftDot, vk => vk is LCtrl or RShift));
        Assert.False(InputDiagnostics.ModifiersMatchPhysical(ctrlShiftDot, vk => vk == LCtrl));
    }

    [Fact]
    public void ComboPoller_SkipsWhenHookStillReceivesKeys()
    {
        var poller = TapKeyPoller.ForCombo(() => 1_050);

        Assert.Null(poller.Observe(1_000, Space, isDown: true));
        Assert.Null(poller.Observe(1_080, Space, isDown: false));
    }

    [Fact]
    public void ComboPoller_ReportsWhenHookWentSilent()
    {
        var poller = TapKeyPoller.ForCombo(() => 100);

        Assert.Null(poller.Observe(1_000, Space, isDown: true));
        var silent = poller.Observe(1_080, Space, isDown: false);

        Assert.NotNull(silent);
        Assert.Equal(80, silent.Value.HeldMs);
        Assert.Equal(980, silent.Value.HookSawTapKeyAgeMs);
        Assert.Null(silent.Value.Burst);
    }

    [Fact]
    public void ComboPoller_NeverSeenAnyHookEventCountsAsSilent()
    {
        var poller = TapKeyPoller.ForCombo(() => 0);

        Assert.Null(poller.Observe(1_000, Space, isDown: true));
        var silent = poller.Observe(1_080, Space, isDown: false);

        Assert.NotNull(silent);
        Assert.Null(silent.Value.HookSawTapKeyAgeMs);
    }

    [Fact]
    public void ComboPoller_ThirdSilentPressCarriesBurst()
    {
        var poller = TapKeyPoller.ForCombo(() => 0);

        Assert.Null(poller.Observe(1_000, Space, isDown: true));
        Assert.Null(poller.Observe(1_080, Space, isDown: false)?.Burst);
        Assert.Null(poller.Observe(1_500, Space, isDown: true));
        Assert.Null(poller.Observe(1_580, Space, isDown: false)?.Burst);
        Assert.Null(poller.Observe(2_000, Space, isDown: true));
        var third = poller.Observe(2_080, Space, isDown: false);

        Assert.NotNull(third);
        var burst = third.Value.Burst;
        Assert.NotNull(burst);
        Assert.Equal(3, burst.Value.Taps);
        Assert.Equal([500L, 500L], burst.Value.GapsMs);
    }

    // ---- 修饰键账本对照 ----

    [Fact]
    public void Keys_AreDisplayedReadably()
    {
        Assert.Equal("左 Shift", InputDiagnostics.DescribeKey(LShift));
        Assert.Equal("D", InputDiagnostics.DescribeKey(D));
        Assert.Equal("7", InputDiagnostics.DescribeKey((uint)'7'));
        Assert.Equal("F2", InputDiagnostics.DescribeKey(0x71));
        Assert.Equal("无", InputDiagnostics.DescribeVks([]));
        Assert.Equal("左 Shift、左 Ctrl", InputDiagnostics.DescribeVks([LShift, LCtrl]));
        Assert.Equal("是", InputDiagnostics.YesNo(true));
        Assert.Equal("否", InputDiagnostics.YesNo(false));
    }

    [Fact]
    public void Ledger_FlagsStaleEntryWhoseKeyUpWasMissed()
    {
        var line = InputDiagnostics.DescribeModifierLedger([LShift], _ => false);

        Assert.Contains("账本=左 Shift", line);
        Assert.Contains("物理按下=无", line);
        Assert.Contains("账本里有但物理没按着：左 Shift（抬起多半丢了）", line);
        Assert.DoesNotContain("物理按着但账本没有", line);
    }

    [Fact]
    public void Ledger_FlagsPhysicalModifierMissingFromTheLedger()
    {
        var line = InputDiagnostics.DescribeModifierLedger([], vk => vk == LShift);

        Assert.Contains("账本=无", line);
        Assert.Contains("物理按下=左 Shift", line);
        Assert.Contains("物理按着但账本没有：左 Shift", line);
        Assert.DoesNotContain("账本里有但物理没按着", line);
    }

    [Fact]
    public void Ledger_GenericModifierMatchesEitherSideAndReportsNoWarnings()
    {
        var line = InputDiagnostics.DescribeModifierLedger([Native.VK_SHIFT], vk => vk == RShift);

        Assert.Contains("账本=Shift", line);
        Assert.Contains("物理按下=右 Shift", line);
        Assert.DoesNotContain("账本里有但物理没按着", line);
        Assert.DoesNotContain("物理按着但账本没有", line);
    }

    [Fact]
    public void PhysicalModifiers_ListOnlyKeysPressedDown()
    {
        Assert.Equal("无", InputDiagnostics.DescribePhysicalModifiers(_ => false));
        Assert.Equal("右 Shift、左 Ctrl",
            InputDiagnostics.DescribePhysicalModifiers(vk => vk is LCtrl or RShift));
    }

    // ---- 钩子内部状态 ----

    private static nint Fire(
        LowLevelKeyboardHook hook, uint vk, nint extraInfo,
        uint flags = Native.LLKHF_INJECTED, int message = Native.WM_KEYDOWN, uint scan = 0x1E)
    {
        var raw = new Native.KBDLLHOOKSTRUCT
        {
            vkCode = vk,
            scanCode = scan,
            flags = flags,
            dwExtraInfo = extraInfo,
        };
        var memory = Marshal.AllocHGlobal(Marshal.SizeOf<Native.KBDLLHOOKSTRUCT>());
        try
        {
            Marshal.StructureToPtr(raw, memory, false);
            return hook.Proc(0, message, memory);
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    private static nint Physical(LowLevelKeyboardHook hook, uint vk, uint scan = 0x2A, bool up = false) =>
        Fire(hook, vk, 0, flags: 0, message: up ? Native.WM_KEYUP : Native.WM_KEYDOWN, scan: scan);

    [Fact]
    public void Hook_TracksEventAndTapKeyActivityButSkipsSelfInjectedEvents()
    {
        var now = 1_000L;
        var hook = new LowLevelKeyboardHook { OnKeyDown = _ => false };
        hook.Clock = () => now;
        hook.TapKey = LShift;

        Fire(hook, LShift, Native.SelfInjectedTag, flags: 0);
        Assert.Equal(0, hook.LastEventTick);
        Assert.Equal(0, hook.LastTapKeyTick);

        Physical(hook, LShift);
        Assert.Equal(1_000, hook.LastEventTick);
        Assert.Equal(1_000, hook.LastTapKeyTick);
        Assert.False(hook.LastTapKeyWasUp);

        now = 1_120;
        Physical(hook, D, 0x20);
        Assert.Equal(1_120, hook.LastEventTick);
        Assert.Equal(1_000, hook.LastTapKeyTick);

        now = 1_180;
        Physical(hook, LShift, up: true);
        Assert.Equal(1_180, hook.LastTapKeyTick);
        Assert.True(hook.LastTapKeyWasUp);

        hook.TapKey = RShift;
        Assert.Equal(0, hook.LastTapKeyTick);
        Assert.False(hook.LastTapKeyWasUp);
    }

    [Fact]
    public void Hook_DescribeState_ExposesStaleLedgerSwallowedKeysAndActivity()
    {
        var now = 1_000L;
        var hook = new LowLevelKeyboardHook { OnKeyDown = key => key.Vk == D };
        hook.Clock = () => now;
        hook.TapKey = LShift;
        hook.PhysicalDown = _ => false;

        Physical(hook, LShift);
        now = 1_100;
        Physical(hook, D, 0x20);
        now = 1_200;

        var lines = hook.DescribeState(now);

        Assert.Contains(lines, line => line.StartsWith("钩子：", StringComparison.Ordinal)
            && line.Contains("键盘=没装", StringComparison.Ordinal)
            && line.Contains("切档键=左 Shift", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("钩子修饰键账本：账本=左 Shift；物理按下=无", StringComparison.Ordinal)
            && line.Contains("账本里有但物理没按着：左 Shift（抬起多半丢了）", StringComparison.Ordinal));
        Assert.Contains("被吞键：D（已吞 100 ms）", lines);
        Assert.Contains("Alt 延迟：无", lines);
        Assert.Contains(lines, line => line.StartsWith("钩子活性：", StringComparison.Ordinal)
            && line.Contains("最近按键事件 100 ms 前（累计 2 条）", StringComparison.Ordinal)
            && line.Contains("最近收到切档键 200 ms 前（按下）", StringComparison.Ordinal));
    }

    // ---- 快照批量写入 ----

    [Fact]
    public void DatedLines_WritePerLineTimestampsInOneFile()
    {
        var dir = TempDir();
        try
        {
            var basePath = Path.Combine(dir, "input.log");
            var now = new DateTime(2026, 12, 25, 10, 0, 0);
            FileLog.AppendDatedLines(basePath, 1000, keepDays: 7, now,
            [
                (now, "卡住诊断：触发"),
                (new DateTime(2026, 12, 25, 9, 59, 58, 123), "  快照：明细"),
                (new DateTime(2026, 12, 25, 9, 59, 57), "    单敲切档 → 英文"),
            ]);

            var path = Path.Combine(dir, "input-2026-12-25.log");
            Assert.Equal(
                "2026-12-25 10:00:00.000 卡住诊断：触发" + Environment.NewLine
                + "2026-12-25 09:59:58.123   快照：明细" + Environment.NewLine
                + "2026-12-25 09:59:57.000     单敲切档 → 英文" + Environment.NewLine,
                File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DatedLines_RotateOversizedFileJustLikeSingleLines()
    {
        var dir = TempDir();
        try
        {
            var basePath = Path.Combine(dir, "input.log");
            var now = new DateTime(2026, 12, 25, 10, 0, 0);
            var path = Path.Combine(dir, "input-2026-12-25.log");
            File.WriteAllText(path, new string('x', 100));

            FileLog.AppendDatedLines(basePath, 50, keepDays: 7, now, [(now, "新的")]);

            var old = Path.Combine(dir, "input-2026-12-25.old.log");
            Assert.True(File.Exists(old));
            Assert.DoesNotContain("新的", File.ReadAllText(old));
            Assert.Equal("2026-12-25 10:00:00.000 新的" + Environment.NewLine, File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DatedLines_EmptyList_WritesNothing()
    {
        var dir = TempDir();
        try
        {
            var basePath = Path.Combine(dir, "input.log");
            FileLog.AppendDatedLines(basePath, 1000, keepDays: 7, new DateTime(2026, 12, 25), []);
            Assert.Empty(Directory.EnumerateFiles(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"bobime-diag-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
