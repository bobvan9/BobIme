using System.Xml.Linq;
using BobIme.Shell;

namespace BobIme.Core.Tests;

public class AutoUpdateTests
{
    private const string AbcSha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

    [Fact]
    public void InstallerArguments_AreSilentAndRelaunchOnlyWhenRequested()
    {
        var quiet = AutoUpdater.InstallerArguments(false);
        var relaunch = AutoUpdater.InstallerArguments(true);

        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-", quiet);
        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /RELAUNCH=1", relaunch);
    }

    [Fact]
    public async Task VerifySha256Async_AcceptsMatchingHashAndRejectsEverythingElse()
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "installer.exe");
            File.WriteAllText(path, "abc");

            Assert.Equal(AbcSha256, await AutoUpdater.ComputeSha256Async(path));
            Assert.True(await AutoUpdater.VerifySha256Async(path, AbcSha256));
            Assert.True(await AutoUpdater.VerifySha256Async(path, AbcSha256.ToUpperInvariant()));
            Assert.False(await AutoUpdater.VerifySha256Async(path, new string('0', 64)));
            Assert.False(await AutoUpdater.VerifySha256Async(path, "sha256:" + AbcSha256));
            Assert.False(await AutoUpdater.VerifySha256Async(path, ""));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CleanOldInstallers_KeepsTheCurrentSetupAndUnrelatedFiles()
    {
        var dir = TempDir();
        try
        {
            var old = Path.Combine(dir, "BobIme-Setup-1.1.30.exe");
            var current = Path.Combine(dir, "BobIme-Setup-1.1.31.exe");
            var other = Path.Combine(dir, "notes.txt");
            File.WriteAllText(old, "old");
            File.WriteAllText(current, "current");
            File.WriteAllText(other, "notes");

            AutoUpdater.CleanOldInstallers(dir, Path.GetFileName(current));

            Assert.False(File.Exists(old));
            Assert.True(File.Exists(current));
            Assert.True(File.Exists(other));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void BuildTaskXml_DefinesDailyThreeAmHighestAvailableTaskWithLogonFallback()
    {
        const string exe = @"C:\Program Files\Bob & Co\BobIme.Shell.exe";
        const string sid = "S-1-5-21-3333446695-3585903820-1470726129-1002";
        var registeredAt = new DateTime(2026, 12, 25, 14, 5, 0);

        var xml = UpdateTask.BuildTaskXml(exe, sid, registeredAt);

        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-16\"?>", xml);

        var document = XDocument.Parse(xml);
        var ns = document.Root!.Name.Namespace;
        Assert.Equal("Task", document.Root.Name.LocalName);
        Assert.Equal("1.2", (string?)document.Root.Attribute("version"));

        var triggers = document.Root.Element(ns + "Triggers")!;
        var daily = triggers.Element(ns + "CalendarTrigger")!;
        Assert.Equal("2026-12-25T03:00:00", daily.Element(ns + "StartBoundary")!.Value);
        Assert.Equal("true", daily.Element(ns + "Enabled")!.Value);
        Assert.Equal("1", daily.Element(ns + "ScheduleByDay")!.Element(ns + "DaysInterval")!.Value);

        var logon = triggers.Element(ns + "LogonTrigger")!;
        Assert.Equal(sid, logon.Element(ns + "UserId")!.Value);
        Assert.Equal("PT30S", logon.Element(ns + "Delay")!.Value);

        var principal = document.Root.Element(ns + "Principals")!.Element(ns + "Principal")!;
        Assert.Equal(sid, principal.Element(ns + "UserId")!.Value);
        Assert.Equal("InteractiveToken", principal.Element(ns + "LogonType")!.Value);
        Assert.Equal("HighestAvailable", principal.Element(ns + "RunLevel")!.Value);

        var settings = document.Root.Element(ns + "Settings")!;
        Assert.Equal("IgnoreNew", settings.Element(ns + "MultipleInstancesPolicy")!.Value);
        Assert.Equal("false", settings.Element(ns + "DisallowStartIfOnBatteries")!.Value);
        Assert.Equal("true", settings.Element(ns + "StartWhenAvailable")!.Value);
        Assert.Equal("true", settings.Element(ns + "AllowStartOnDemand")!.Value);

        var exec = document.Root.Element(ns + "Actions")!.Element(ns + "Exec")!;
        Assert.Equal(exe, exec.Element(ns + "Command")!.Value);
        Assert.Equal("--auto-update", exec.Element(ns + "Arguments")!.Value);
        Assert.Equal(@"C:\Program Files\Bob & Co", exec.Element(ns + "WorkingDirectory")!.Value);
        Assert.Contains("&amp; Co", xml);
    }

    [Fact]
    public void BuildTaskXml_UsesTheRegistrationDaysDateEvenBeforeThreeAm()
    {
        var xml = UpdateTask.BuildTaskXml(@"C:\BobIme\BobIme.Shell.exe", "S-1-5-18", new DateTime(2026, 12, 25, 1, 30, 0));

        Assert.Contains("<StartBoundary>2026-12-25T03:00:00</StartBoundary>", xml);
        Assert.Contains("<Date>2026-12-25T01:30:00</Date>", xml);
    }

    [Fact]
    public void ChooseResult_TakesTheSourceThatBringsAnInstaller()
    {
        // 国内更新点读到新版但没给可校验的安装包时，自动更新用不了；这时候要看 GitHub 有没有。
        var bare = Newer(installer: null);
        var usable = Newer(installer: new ReleaseAsset(
            "BobIme-Setup-1.1.37.exe", UpdateChecker.GitHubDownloadPrefix + "v1.1.37/BobIme-Setup-1.1.37.exe", AbcSha256, 100));

        Assert.Same(usable, UpdateChecker.ChooseResult(bare, usable, "1.1.36", "", ""));
        Assert.Same(usable, UpdateChecker.ChooseResult(null, usable, "1.1.36", "国内更新点回了 404。", ""));
    }

    [Fact]
    public void ChooseResult_StillReportsANewerVersionNothingCanInstall()
    {
        // 两边都只给得出版本号：照实说「有新版」，别退化成「查更新失败」。
        var mirror = Newer(installer: null);
        var github = Newer(installer: null);

        Assert.Same(mirror, UpdateChecker.ChooseResult(mirror, github, "1.1.36", "", ""));
        Assert.Same(github, UpdateChecker.ChooseResult(null, github, "1.1.36", "", ""));
    }

    [Fact]
    public void ChooseResult_UpToDateNeedsNoInstaller()
    {
        var upToDate = new UpdateChecker.Result(UpdateState.UpToDate, "1.1.36", "1.1.36", "https://app.bkerp.cn/bobime/", "");

        Assert.Same(upToDate, UpdateChecker.ChooseResult(upToDate, null, "1.1.36", "", ""));
    }

    [Fact]
    public void ChooseResult_NothingFromAnywhere_FailsWithBothReasons()
    {
        var result = UpdateChecker.ChooseResult(null, null, "1.1.36", "国内更新点回了 503。", "GitHub请求失败：超时。");

        Assert.Equal(UpdateState.Failed, result.State);
        Assert.Contains("国内更新点回了 503。", result.Detail);
        Assert.Contains("GitHub请求失败：超时。", result.Detail);
    }

    [Fact]
    public void CanInstallNow_NeedsANewerVersionAndAVerifiedInstaller()
    {
        var installer = new ReleaseAsset(
            "BobIme-Setup-1.1.37.exe", UpdateChecker.GitHubDownloadPrefix + "v1.1.37/BobIme-Setup-1.1.37.exe", AbcSha256, 100);

        // 「关于」页里点检查更新：有新版又有可校验的安装包才当场装。
        Assert.True(UpdateFlow.CanInstallNow(Newer(installer)));
        Assert.False(UpdateFlow.CanInstallNow(Newer(installer: null)));
        Assert.False(UpdateFlow.CanInstallNow(
            new UpdateChecker.Result(UpdateState.UpToDate, "1.1.37", "1.1.37", "https://app.bkerp.cn/bobime/", "") { Installer = installer }));
        Assert.False(UpdateFlow.CanInstallNow(
            new UpdateChecker.Result(UpdateState.Failed, "1.1.36", "", "", "超时") { Installer = installer }));
    }

    private static UpdateChecker.Result Newer(ReleaseAsset? installer) =>
        new(UpdateState.Newer, "1.1.36", "1.1.37", "https://app.bkerp.cn/bobime/", "") { Installer = installer };

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"bobime-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
