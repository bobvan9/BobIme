using BobIme.Core;

namespace BobIme.Shell;

/// <summary>
/// 启动后自动更新入口：先等一会儿，然后请安装时登记的自动更新任务（每天凌晨 3 点跑同一任务）立刻跑一次。
/// 任务可用就不再由托盘进程自己反复查；任务不存在或触发失败时退回旧办法：每 12 小时查一次，
/// 查到比本机新、且没为它提示过的新版就用托盘气泡提醒用户，点气泡打开下载页。查不到一律不吭声。
/// 提示过的版本记在 <c>%APPDATA%\BobIme\update-notified.txt</c>，同一版不反复弹。
/// </summary>
internal sealed class UpdateNotice : IDisposable
{
    /// <summary>第一次查放在启动一会儿之后：开机时加载码表、抢前台窗口，不差这半分钟。</summary>
    public const int FirstDelayMs = 30_000;

    /// <summary>退回气泡提示时每 12 小时查一次：够及时，先走国内更新点，对 GitHub 匿名接口的额度也几乎没压力。</summary>
    public const int IntervalMs = 12 * 60 * 60 * 1000;

    private readonly NotifyIcon _tray;
    private readonly Form _owner;
    private readonly System.Windows.Forms.Timer _timer = new();

    private string _notified;
    private UpdateChecker.Result? _found;
    private bool _attemptedTask;
    private bool _taskTriggered;
    private bool _checking;
    private bool _disposed;

    public UpdateNotice(NotifyIcon tray, Form owner)
    {
        _tray = tray;
        _owner = owner;
        _notified = LoadNotified();
        _tray.BalloonTipClicked += OnBalloonTipClicked;
        _timer.Interval = FirstDelayMs;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    /// <summary>该不该为这次结果弹气泡：只有查到新版、并且比上次提示过的还新才弹。</summary>
    public static bool ShouldNotify(UpdateChecker.Result result, string notified) =>
        result.State == UpdateState.Newer &&
        (notified.Length == 0 || ReleaseInfo.Compare(result.Latest, notified) > 0);

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_checking || _disposed)
        {
            return;
        }

        _checking = true;
        _timer.Stop();
        try
        {
            if (!_attemptedTask)
            {
                _attemptedTask = true;
                var triggered = await Task.Run(UpdateTask.TryRun);
                if (_disposed)
                {
                    return;
                }

                if (triggered)
                {
                    _taskTriggered = true;
                    UpdateLog.Write("启动触发自动更新任务成功，由计划任务负责检查与每晚 3 点更新。");
                    return;
                }

                UpdateLog.Write("启动触发自动更新任务失败，退回托盘查更新和气泡提示。");
            }

            var result = await UpdateChecker.CheckAsync();
            if (_disposed)
            {
                return;
            }

            if (ShouldNotify(result, _notified))
            {
                Notify(result);
            }
        }
        catch (Exception)
        {
            // 自动检查是搭头，出了任何岔子都不能把常驻进程带崩。
        }
        finally
        {
            _checking = false;
            if (!_disposed && !_taskTriggered)
            {
                _timer.Interval = IntervalMs;
                _timer.Start();
            }
        }
    }

    /// <summary>弹一次气泡并把这一版记成已提示；点气泡时用 <see cref="_found"/> 里的地址开浏览器。</summary>
    private void Notify(UpdateChecker.Result result)
    {
        // 先记账再弹：就算系统把气泡吞了（勿扰、关了通知），同一版也不反复骚扰。
        _notified = result.Latest;
        SaveNotified(_notified);
        _found = result;
        _tray.ShowBalloonTip(
            10_000,
            "Bob 五笔有新版本",
            $"{result.Latest} 已发布（本机是 {result.Current}）。点击这条通知打开下载页。",
            ToolTipIcon.Info);
    }

    private void OnBalloonTipClicked(object? sender, EventArgs e)
    {
        if (_found is not { } found)
        {
            return;
        }

        _found = null;
        UpdateFlow.OpenInBrowser(_owner, found.Url, "Bob 五笔");
    }

    // 单独一个小文件，跟 settings.json 分开：这是「提示过没有」的运行状态，不进导出/导入。
    private static string NotifiedPath => Path.Combine(
        Path.GetDirectoryName(AppSettings.FilePath)!, "update-notified.txt");

    private static string LoadNotified()
    {
        try
        {
            return File.Exists(NotifiedPath) ? File.ReadAllText(NotifiedPath).Trim() : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static void SaveNotified(string version)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(NotifiedPath)!);
            File.WriteAllText(NotifiedPath, version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 记不住就算了：顶多下次再弹一次，不能影响常驻。
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
        _tray.BalloonTipClicked -= OnBalloonTipClicked;
    }
}
