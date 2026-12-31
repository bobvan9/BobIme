using System.ComponentModel;
using System.Diagnostics;

namespace BobIme.Shell;

/// <summary>
/// 启动时的那一次更新检查：托盘起来一会儿就去请安装程序登记好的自动更新任务立刻跑一次
/// （每天凌晨 3 点跑的是同一个任务），由它以当前用户最高权限静默下载、校验、安装，全程不打扰人。
/// 任务不在（没登记、被删掉、没权限）就直接以隐藏子进程自己跑一次 <c>--auto-update</c>，
/// 区别只是安装那一步会弹一次 UAC——反正总比一直停在旧版本强。
/// 更新只在三处发生：每次启动（含手动从托盘退出再启动、电脑重启后自启）、每天凌晨 3 点的计划任务、
/// 设置「关于」页里手动点「检查更新」。**没有托盘气泡提示这回事了**：
/// 1.1.38 之前查不到任务就退回「每 12 小时查一次 + 气泡提示」，用户明确要求去掉。
/// </summary>
internal sealed class StartupUpdate : IDisposable
{
    /// <summary>启动后多久去触发：托盘、码表、钩子先站稳，别跟开机那一堆自启抢，但也别拖成半分钟。</summary>
    public const int DelayMs = 10_000;

    private readonly System.Windows.Forms.Timer _timer = new();
    private bool _fired;
    private bool _disposed;

    public StartupUpdate()
    {
        TryDeleteNotifiedFile();
        _timer.Interval = DelayMs;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    /// <summary>老版本留下的「这一版提示过没有」记录，气泡提示删掉之后它也没用了，顺手清掉这一个文件。</summary>
    private static void TryDeleteNotifiedFile()
    {
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(AppSettings.FilePath)!, "update-notified.txt");
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清不掉就算了：没人再读它，也不影响更新。
        }
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_fired || _disposed)
        {
            return;
        }

        _fired = true;
        _timer.Stop();

        // 自动更新是搭头：出任何岔子都只记日志，不能把常驻进程带崩。
        try
        {
            if (await Task.Run(UpdateTask.TryRun))
            {
                UpdateLog.Write("启动触发自动更新任务成功，检查与静默安装交给计划任务。");
                return;
            }

            UpdateLog.Write("启动触发自动更新任务没成（任务未登记或被拒），直接自己跑一次 --auto-update。");
        }
        catch (Exception ex)
        {
            UpdateLog.Write($"启动触发自动更新任务出错：{FileLog.Clip(ex.Message, 200)}，改为自己跑一次 --auto-update。");
        }

        if (_disposed)
        {
            return;
        }

        RunAutoUpdateProcess();
    }

    /// <summary>以隐藏子进程跑一次 <c>--auto-update</c>：它自己查、自己下载校验，查到新版就把安装程序交出去。</summary>
    private static void RunAutoUpdateProcess()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            UpdateLog.Write("启动检查更新：读不到本程序路径，跳过这次检查。");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(exe)
            {
                Arguments = UpdateTask.AutoUpdateArgument,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            UpdateLog.Write("已启动 --auto-update 子进程检查更新。");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            UpdateLog.Write($"启动 --auto-update 子进程失败：{FileLog.Clip(ex.Message, 200)}");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
    }
}
