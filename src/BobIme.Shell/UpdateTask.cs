using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace BobIme.Shell;

/// <summary>
/// 自动更新计划任务（<c>BobImeAutoUpdate</c>）：安装程序提权登记，卸载时删掉。
/// 每天凌晨 3 点以当前用户最高权限运行 <c>BobIme.Shell.exe --auto-update</c>，不弹 UAC；
/// 另加登录后延迟 30 秒的触发器兜底，托盘进程启动时也会通过 <see cref="TryRun"/> 主动触发一次。
/// </summary>
internal static class UpdateTask
{
    internal const string TaskName = "BobImeAutoUpdate";
    internal const string AutoUpdateArgument = "--auto-update";
    internal const string RegisterArgument = "--register-update-task";
    internal const int RunHour = 3;
    internal const int LogonDelaySeconds = 30;

    public static int RegisterCli()
    {
        var registered = Register(out var detail);
        UpdateLog.Write(registered
            ? $"已登记自动更新任务 {TaskName}（每天 {RunHour}:00 及登录后 {LogonDelaySeconds} 秒）：{FileLog.Clip(detail, 200)}"
            : $"登记自动更新任务 {TaskName} 失败：{FileLog.Clip(detail, 200)}");
        return registered ? 0 : 1;
    }

    public static bool Register(out string detail)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
        {
            detail = $"找不到程序文件：{exe}";
            return false;
        }

        string userId;
        try
        {
            userId = WindowsIdentity.GetCurrent().User?.Value ?? "";
        }
        catch (Exception ex)
        {
            detail = ex.Message;
            return false;
        }

        if (userId.Length == 0)
        {
            detail = "读不出当前用户 SID。";
            return false;
        }

        var xmlPath = Path.Combine(Path.GetTempPath(), $"bobime-update-task-{Guid.NewGuid():N}.xml");
        try
        {
            var xml = BuildTaskXml(exe, userId, DateTime.Now);
            File.WriteAllText(xmlPath, xml, Encoding.Unicode);
            var code = RunSchTasks(
                ["/Create", "/TN", TaskName, "/XML", xmlPath, "/F"], 15_000, out var output);
            detail = code == 0 ? output : $"退出码 {code}：{output}";
            return code == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            detail = ex.Message;
            return false;
        }
        finally
        {
            try
            {
                File.Delete(xmlPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时任务 XML 删不掉就留着，不影响已登记的任务。
            }
        }
    }

    /// <summary>请任务计划程序立刻跑一次自动更新任务；任务不存在或没权限时返回 false，由调用方自己起一个 --auto-update 子进程。</summary>
    public static bool TryRun()
    {
        try
        {
            return RunSchTasks(["/Run", "/TN", TaskName], 5_000, out _) == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>生成任务计划程序的任务定义 XML；时间按本机本地时区，日期取登记当天。</summary>
    internal static string BuildTaskXml(string exePath, string userId, DateTime registeredAt)
    {
        var start = registeredAt.Date.AddHours(RunHour)
            .ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        var date = registeredAt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        var user = Escape(userId);
        var command = Escape(exePath);
        var workingDirectory = Escape(Path.GetDirectoryName(exePath) ?? "");
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Date>{date}</Date>
                <Author>Bob</Author>
                <Description>Bob 五笔自动更新：每天凌晨 {RunHour} 点以及登录后检查并静默安装新版。</Description>
                <URI>\{TaskName}</URI>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{user}</UserId>
                  <Delay>PT{LogonDelaySeconds}S</Delay>
                </LogonTrigger>
                <CalendarTrigger>
                  <StartBoundary>{start}</StartBoundary>
                  <Enabled>true</Enabled>
                  <ScheduleByDay>
                    <DaysInterval>1</DaysInterval>
                  </ScheduleByDay>
                </CalendarTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{user}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT30M</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{command}</Command>
                  <Arguments>{AutoUpdateArgument}</Arguments>
                  <WorkingDirectory>{workingDirectory}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    private static string Escape(string value) => SecurityElement.Escape(value) ?? "";

    private static int RunSchTasks(IReadOnlyList<string> arguments, int timeoutMs, out string output)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("没能启动 schtasks.exe。");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeoutMs))
        {
            TryKill(process);
            output = "schtasks.exe 超时。";
            return -1;
        }

        var text = string.Join(" ", new[]
            {
                stdout.GetAwaiter().GetResult().Trim(),
                stderr.GetAwaiter().GetResult().Trim(),
            }
            .Where(line => line.Length > 0));
        output = text;
        return process.ExitCode;
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // 已经退出就算了。
        }
    }
}
