using System.Diagnostics;
using BobIme.Core;

namespace BobIme.Shell;

/// <summary>
/// 「关于」页里那条「检查更新」的全部界面动作：查一次、按结果说一句，
/// 有新版本且更新源给了可校验的安装包时，问一句就在原地下载装了（复用 <see cref="AutoUpdater.InstallNowAsync"/>），
/// 没有可校验的安装包才退回去开下载页。
/// 入口只有那一个链接，所以防重入也收在这儿——检查期间整张窗口挂沙漏，再点不发第二个请求。
/// 开浏览器这一步也收在这儿给「打开主页」共用；「关于」页里的「打开日志目录」由 SettingsForm 直接开资源管理器。
/// </summary>
internal static class UpdateFlow
{
    /// <summary>链接上的文字，<see cref="RunAsync"/> 靠它认是哪一条链接被点了。</summary>
    public const string CheckLabel = "检查更新";

    private static bool _running;

    /// <summary>这条结果能不能当场下载安装：得是新版本，而且更新源给出了验过 SHA-256 的安装包。</summary>
    internal static bool CanInstallNow(UpdateChecker.Result result) =>
        result.State == UpdateState.Newer && result.Installer is not null;

    public static async Task RunAsync(Form owner, string label)
    {
        if (label != CheckLabel || _running)
        {
            return;
        }

        _running = true;
        owner.UseWaitCursor = true;
        UpdateChecker.Result result;
        try
        {
            result = await UpdateChecker.CheckAsync();
        }
        finally
        {
            owner.UseWaitCursor = false;
            _running = false;
        }

        // 对话框在结果之后才弹：MessageBox 是阻塞的，压着沙漏等人点确定没道理。
        await ShowResultAsync(owner, result);
    }

    private static async Task ShowResultAsync(Form owner, UpdateChecker.Result result)
    {
        switch (result.State)
        {
            case UpdateState.Failed:
                MessageBox.Show(owner, $"没能查到最新版本：{result.Detail}\n本机这份是 {result.Current}。", CheckLabel);
                break;

            case UpdateState.UpToDate:
                MessageBox.Show(owner, $"已经是最新版 {result.Current}。", CheckLabel);
                break;

            case UpdateState.Newer when result.Installer is { } asset:
                var answer = MessageBox.Show(
                    owner,
                    $"有新版本：{result.Latest}（本机这份是 {result.Current}）\n要现在下载并安装吗？装完会自动重新打开。",
                    CheckLabel,
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);
                if (answer == DialogResult.Yes)
                {
                    await InstallAsync(owner, result, asset);
                }
                else if (MessageBox.Show(
                             owner,
                             $"要打开下载页吗？{result.Url}",
                             CheckLabel,
                             MessageBoxButtons.YesNo,
                             MessageBoxIcon.Information) == DialogResult.Yes)
                {
                    OpenInBrowser(owner, result.Url, CheckLabel);
                }

                break;

            case UpdateState.Newer:
                // 只有版本号、没有能校验的安装包：自动装不了，只能把下载页递过去。
                if (MessageBox.Show(
                        owner,
                        $"有新版本：{result.Latest}（本机这份是 {result.Current}）\n"
                        + "更新源这次没给出可校验的安装包，要打开下载页手动装吗？",
                        CheckLabel,
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Information) == DialogResult.Yes)
                {
                    OpenInBrowser(owner, result.Url, CheckLabel);
                }

                break;
        }
    }

    /// <summary>下载、校验、把安装程序交出去；安装程序会请本进程退出，装完自己把常驻程序拉起来。</summary>
    private static async Task InstallAsync(Form owner, UpdateChecker.Result result, ReleaseAsset asset)
    {
        using var progress = new DownloadProgressForm(result.Latest, asset.Size);
        progress.Show(owner);
        owner.UseWaitCursor = true;
        bool installed;
        try
        {
            var reporter = new Progress<long>(done => progress.Report(done, asset.Size));
            installed = await AutoUpdater.InstallNowAsync(asset, result.Latest, reporter);
        }
        finally
        {
            owner.UseWaitCursor = false;
            progress.Close();
        }

        if (!installed)
        {
            if (MessageBox.Show(
                    owner,
                    $"这次没能装上 {result.Latest}，原因记在 update 日志里。\n要打开下载页手动装吗？",
                    CheckLabel,
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning) == DialogResult.Yes)
            {
                OpenInBrowser(owner, result.Url, CheckLabel);
            }

            return;
        }

        // 安装程序要替换正在使用的 exe/dll，会先把常驻进程收掉；这里主动退，别让它等。
        Application.Exit();
    }

    /// <summary>叫系统默认的浏览器开一个地址；开不成只说一句，把地址原样留在框里给人复制。</summary>
    internal static void OpenInBrowser(Form owner, string url, string caption)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, $"没能叫浏览器打开：{ex.Message}\n地址：{url}", caption);
        }
    }

    /// <summary>下载时那点反馈：一个进度条加一行字，无按钮，装好或失败由调用方关掉。</summary>
    private sealed class DownloadProgressForm : Form
    {
        private const int BarMaximum = 1000;

        private readonly string _version;
        private readonly long _total;
        private readonly Label _label;
        private readonly ProgressBar _bar;

        public DownloadProgressForm(string version, long total)
        {
            _version = version;
            _total = total;
            Text = "检查更新";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ControlBox = false;
            ClientSize = new Size(400, 96);

            _label = new Label
            {
                Location = new Point(16, 18),
                Size = new Size(368, 20),
                Text = "正在下载安装包…",
            };
            _bar = new ProgressBar
            {
                Location = new Point(16, 48),
                Size = new Size(368, 20),
                Maximum = BarMaximum,
                Style = _total > 0 ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee,
                MarqueeAnimationSpeed = 30,
            };
            Controls.Add(_label);
            Controls.Add(_bar);
        }

        public void Report(long done, long total)
        {
            if (IsDisposed)
            {
                return;
            }

            if (total > 0)
            {
                var percent = (int)Math.Clamp(done * 100 / total, 0, 100);
                _bar.Value = Math.Min(BarMaximum, (int)(done * BarMaximum / total));
                _label.Text = $"正在下载 {_version}：{Percent(percent)}（{Megabytes(done)} / {Megabytes(total)}）";
            }
            else
            {
                _label.Text = $"正在下载 {_version}：{Megabytes(done)}";
            }
        }

        private static string Megabytes(long bytes) => $"{bytes / 1024.0 / 1024.0:0.0} MB";

        private static string Percent(int percent) => $"{percent}%";
    }
}
