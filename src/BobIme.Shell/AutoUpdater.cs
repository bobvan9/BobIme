using System.Diagnostics;
using System.Security.Cryptography;
using BobIme.Core;

namespace BobIme.Shell;

/// <summary>自动更新日志：写到 <c>%APPDATA%\BobIme\update-yyyy-MM-dd.log</c>，按天分文件、单日上限 128 KB、保留 14 天。</summary>
internal static class UpdateLog
{
    internal const long MaxBytes = 128 * 1024;
    internal const int KeepDays = 14;

    public static void Write(string message)
    {
        try
        {
            FileLog.AppendDated(CredentialFile.PathOf("update.log"), MaxBytes, KeepDays, message, DateTime.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 日志写不进去不能影响更新本身。
        }
    }
}

/// <summary>
/// 自动更新执行体（<c>BobIme.Shell.exe --auto-update</c>）：由计划任务以当前用户最高权限启动，
/// 也可以由托盘进程在启动 30 秒后通过 <see cref="UpdateTask.TryRun"/> 触发。
/// 查到新版后只认与标签同名、带 SHA-256 摘要、地址在国内更新点或本仓库 Releases 下的安装包：
/// 先试 feed 给的地址，失败再回退到另一个来源；下载到 <c>%LOCALAPPDATA%\BobIme\update\</c>，
/// 校验 SHA-256，再静默启动安装程序后立刻退出，
/// 好让安装程序收掉旧进程并替换正在使用的 exe/dll。安装程序收到 <c>/RELAUNCH=1</c> 时会以普通权限重新拉起程序。
/// 「关于」页里手动点「检查更新」查到新版时走的是同一个执行体的 <see cref="InstallNowAsync"/>，只多一个下载进度回调。
/// </summary>
internal static class AutoUpdater
{
    internal const long MaxInstallerBytes = 200L * 1024 * 1024;
    internal static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);

    private const string MutexName = @"Local\BobIme.AutoUpdate";
    private const string ProcessName = "BobIme.Shell";
    private const string SetupDirectoryName = "update";

    public static int Run()
    {
        using var mutex = new Mutex(true, MutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            return 0;
        }

        try
        {
            return RunAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            UpdateLog.Write($"自动更新失败：{FileLog.Clip(ex.Message, 200)}");
            return 1;
        }
    }

    private static async Task<int> RunAsync()
    {
        UpdateLog.Write($"自动更新开始：本机 {UpdateChecker.CurrentBuild()}");
        var result = await UpdateChecker.CheckAsync().ConfigureAwait(false);
        switch (result.State)
        {
            case UpdateState.Failed:
                UpdateLog.Write($"自动更新检查失败：{FileLog.Clip(result.Detail, 200)}");
                return 1;
            case UpdateState.UpToDate:
                UpdateLog.Write($"已是最新版本 {result.Current}。");
                return 0;
            case UpdateState.Newer:
                break;
            default:
                return 1;
        }

        if (result.Installer is not { } asset)
        {
            UpdateLog.Write($"发现新版 {result.Latest}，但更新源没有可校验的安装包附件，跳过自动更新。");
            return 1;
        }

        if (asset.Size > MaxInstallerBytes)
        {
            UpdateLog.Write($"新版 {result.Latest} 的安装包大小 {asset.Size} 字节超过上限 {MaxInstallerBytes} 字节，跳过自动更新。");
            return 1;
        }

        var directory = UpdateDirectory();
        var target = Path.Combine(directory, ReleaseInfo.InstallerName(result.Latest));
        var sizeText = asset.Size > 0
            ? $"{asset.Size} 字节"
            : "大小未提供";
        UpdateLog.Write($"发现新版 {result.Latest}（本机 {result.Current}），安装包 {asset.Name}（{sizeText}），开始准备下载。");

        try
        {
            if (await IsExistingInstallerValidAsync(target, asset.Sha256).ConfigureAwait(false))
            {
                UpdateLog.Write("本地已有同一安装包且 SHA-256 一致，直接复用。");
            }
            else if (!await DownloadFromSourcesAsync(asset, result.Latest, target).ConfigureAwait(false))
            {
                UpdateLog.Write("自动更新下载/校验失败：所有下载来源都不可用。");
                return 1;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException
            or TaskCanceledException or UnauthorizedAccessException)
        {
            UpdateLog.Write($"自动更新下载/校验失败：{FileLog.Clip(ex.Message, 200)}");
            return 1;
        }

        try
        {
            // 更新进程自己也是 BobIme.Shell.exe，安装程序收旧进程时会连它一起收掉，所以把安装程序交出去就退出。
            var relaunch = OtherShellIsRunning();
            var arguments = InstallerArguments(relaunch);
            UpdateLog.Write($"启动安装程序：{asset.Name} {arguments}");
            Process.Start(new ProcessStartInfo(target)
            {
                UseShellExecute = true,
                Arguments = arguments,
            });
        }
        catch (Exception ex)
        {
            UpdateLog.Write($"启动安装程序失败：{FileLog.Clip(ex.Message, 200)}");
            return 1;
        }

        UpdateLog.Write("已交给安装程序，自动更新进程退出。");
        CleanOldInstallers(directory, Path.GetFileName(target));
        return 0;
    }

    /// <summary>自动更新安装包的落盘目录。</summary>
    internal static string UpdateDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BobIme", SetupDirectoryName);

    /// <summary>静默安装参数；<paramref name="relaunch"/> 为真时安装完成后由安装程序重新拉起常驻进程。</summary>
    internal static string InstallerArguments(bool relaunch) =>
        relaunch
            ? "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /RELAUNCH=1"
            : "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-";

    /// <summary>除当前更新进程外还有常驻托盘进程在跑，装完要把它拉起来。</summary>
    private static bool OtherShellIsRunning()
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(ProcessName);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        try
        {
            return processes.Any(process => process.Id != Environment.ProcessId);
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static async Task<bool> IsExistingInstallerValidAsync(string path, string sha256)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            return await VerifySha256Async(path, sha256).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static async Task<bool> VerifySha256Async(string path, string expectedHex)
    {
        var expected = expectedHex.Trim();
        if (expected.Length != 64)
        {
            return false;
        }

        var actual = await ComputeSha256Async(path).ConfigureAwait(false);
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<string> ComputeSha256Async(string path)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// 「关于」页里点「检查更新」查到新版、用户当场同意装的时候走这条：复用自动更新那套
    /// 下载、SHA-256 校验、静默安装参数和旧包清理，只是把下载进度报给界面，装完由安装程序重新拉起。
    /// 返回 false 表示这次没装成（网络、校验、超上限、起不来安装程序），原因已经写进 update 日志。
    /// </summary>
    internal static async Task<bool> InstallNowAsync(ReleaseAsset asset, string latest, IProgress<long>? progress = null)
    {
        if (asset.Size > MaxInstallerBytes)
        {
            UpdateLog.Write($"手动更新：新版 {latest} 的安装包大小 {asset.Size} 字节超过上限 {MaxInstallerBytes} 字节，不装。");
            return false;
        }

        var directory = UpdateDirectory();
        var target = Path.Combine(directory, ReleaseInfo.InstallerName(latest));
        UpdateLog.Write($"手动更新：发现新版 {latest}，安装包 {asset.Name}，开始准备下载。");

        try
        {
            if (await IsExistingInstallerValidAsync(target, asset.Sha256).ConfigureAwait(false))
            {
                UpdateLog.Write("手动更新：本地已有同一安装包且 SHA-256 一致，直接复用。");
            }
            else if (!await DownloadFromSourcesAsync(asset, latest, target, progress).ConfigureAwait(false))
            {
                UpdateLog.Write("手动更新下载/校验失败：所有下载来源都不可用。");
                return false;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException
            or TaskCanceledException or UnauthorizedAccessException)
        {
            UpdateLog.Write($"手动更新下载/校验失败：{FileLog.Clip(ex.Message, 200)}");
            return false;
        }

        try
        {
            var relaunch = OtherShellIsRunning();
            var arguments = InstallerArguments(relaunch);
            UpdateLog.Write($"手动更新：启动安装程序 {asset.Name} {arguments}");
            Process.Start(new ProcessStartInfo(target)
            {
                UseShellExecute = true,
                Arguments = arguments,
            });
        }
        catch (Exception ex)
        {
            UpdateLog.Write($"手动更新启动安装程序失败：{FileLog.Clip(ex.Message, 200)}");
            return false;
        }

        UpdateLog.Write("手动更新：已交给安装程序。");
        CleanOldInstallers(directory, Path.GetFileName(target));
        return true;
    }

    private static async Task<bool> DownloadFromSourcesAsync(
        ReleaseAsset asset, string tag, string target, IProgress<long>? progress = null)
    {
        var urls = UpdateChecker.DownloadSources(asset, tag);
        if (urls.Count == 0)
        {
            UpdateLog.Write("没有可用的安装包下载地址。");
            return false;
        }

        foreach (var url in urls)
        {
            var label = UpdateChecker.SourceLabel(url);
            try
            {
                await DownloadAsync(asset, url, target, progress).ConfigureAwait(false);
                UpdateLog.Write($"从{label}下载安装包完成，SHA-256 校验通过。");
                return true;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException
                or TaskCanceledException or UnauthorizedAccessException)
            {
                UpdateLog.Write($"从{label}下载/校验失败：{FileLog.Clip(ex.Message, 200)}");
            }
        }

        return false;
    }

    private static async Task DownloadAsync(ReleaseAsset asset, string url, string target, IProgress<long>? progress = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + ".download";
        TryDelete(temp);
        try
        {
            using var http = new HttpClient { Timeout = DownloadTimeout };
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("BobIme");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"下载安装包返回 {(int)response.StatusCode} {response.ReasonPhrase}。");
            }

            if (response.Content.Headers.ContentLength is { } length && length > MaxInstallerBytes)
            {
                throw new InvalidOperationException($"安装包大小 {length} 字节超过上限 {MaxInstallerBytes} 字节。");
            }

            await using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            await using (var output = new FileStream(
                temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaxInstallerBytes)
                    {
                        throw new InvalidOperationException($"安装包超过大小上限 {MaxInstallerBytes} 字节。");
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                    progress?.Report(total);
                }
            }

            var actual = await ComputeSha256Async(temp).ConfigureAwait(false);
            if (!string.Equals(actual, asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"安装包 SHA-256 不符（期望 {asset.Sha256}，实际 {actual}）。");
            }

            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>装完顺手清掉以前下载的旧安装包；正被占用的删不掉就留给下次。</summary>
    internal static void CleanOldInstallers(string directory, string keepFileName)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "BobIme-Setup-*.exe"))
            {
                if (!string.Equals(Path.GetFileName(file), keepFileName, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不影响已经开始的更新。
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时文件删不掉下次覆盖。
        }
    }
}
