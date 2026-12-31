using System.Reflection;
using BobIme.Core;

namespace BobIme.Shell;

/// <summary>「关于」页里那条「检查更新」查出来的三种结果。</summary>
public enum UpdateState
{
    UpToDate,
    Newer,
    Failed,
}

/// <summary>
/// 查更新的网络动作都走它，自动更新（<see cref="AutoUpdater"/>，启动时由 <see cref="StartupUpdate"/> 触发）和「关于」页里的手动查（<see cref="UpdateFlow"/>）：
/// 先读国内更新点的 latest.json，访问不到或内容不合法时再回退到 GitHub Releases，
/// 跟本机这份的版本号比一下，并挑出可验证的安装包附件。
/// 只查、只给出经过校验的下载地址；下载、校验和静默安装由 <see cref="AutoUpdater"/> 负责，
/// 手动查（<see cref="UpdateFlow"/>）和自动更新走的是同一个安装执行体，区别只在手动那次带进度、由用户点头。
/// </summary>
internal static class UpdateChecker
{
    internal const string MirrorBase = "https://app.bkerp.cn/bobime/";
    internal const string MirrorLatestUrl = MirrorBase + "latest.json";
    internal const string GitHubLatestUrl = "https://api.github.com/repos/bobvan9/BobIme/releases/latest";

    /// <summary>下载页地址要拿去开浏览器，所以国内更新点只认这个目录，GitHub 只认本仓库的 Releases 路径。</summary>
    private const string GitHubReleasePrefix = "https://github.com/bobvan9/BobIme/releases/";

    /// <summary>自动更新只从国内更新点目录或本仓库的 Release 附件下载，不能是别的仓库、别的域名或别的协议。</summary>
    internal const string GitHubDownloadPrefix = "https://github.com/bobvan9/BobIme/releases/download/";
    internal const string MirrorPathPrefix = "/bobime/";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    /// <param name="Detail">查不到时要对用户说的那一句，只有 <see cref="UpdateState.Failed"/> 用得上。</param>
    public sealed record Result(UpdateState State, string Current, string Latest, string Url, string Detail)
    {
        /// <summary>可自动安装的安装包（名称、地址、sha256 都验过）；没有或不合规时为 null。</summary>
        public ReleaseAsset? Installer { get; init; }
    }

    internal static bool IsTrustedDownloadUrl(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return url.StartsWith(GitHubDownloadPrefix, StringComparison.Ordinal)
                && HasCleanPath(uri.AbsolutePath, "/bobvan9/BobIme/releases/download/");
        }

        return string.Equals(uri.Host, "app.bkerp.cn", StringComparison.OrdinalIgnoreCase)
            && HasCleanPath(uri.AbsolutePath, MirrorPathPrefix);
    }

    internal static bool IsTrustedReleaseUrl(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return url.StartsWith(GitHubReleasePrefix, StringComparison.Ordinal)
                && HasCleanPath(uri.AbsolutePath, "/bobvan9/BobIme/releases/");
        }

        return string.Equals(uri.Host, "app.bkerp.cn", StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.AbsolutePath, MirrorPathPrefix, StringComparison.Ordinal)
            && uri.Query.Length == 0
            && uri.UserInfo.Length == 0;
    }

    internal static bool IsTrustedInstallerUrl(string? url, string? tag)
    {
        if (!IsTrustedDownloadUrl(url) || !ReleaseInfo.IsVersion(tag)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Host, "app.bkerp.cn", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var name = ReleaseInfo.InstallerName(tag);
        return name.Length > 0
            && string.Equals(uri.AbsolutePath, MirrorPathPrefix + name, StringComparison.Ordinal);
    }

    /// <summary>自动更新的下载来源：先当前 feed 给的地址，再回退到另一个来源；同一地址不重复。</summary>
    internal static IReadOnlyList<string> DownloadSources(ReleaseAsset asset, string? tag)
    {
        var urls = new List<string>();
        Add(asset.Url);

        var name = ReleaseInfo.InstallerName(tag);
        if (name.Length > 0)
        {
            var releaseTag = (tag ?? "").Trim();
            Add($"{GitHubDownloadPrefix}{Uri.EscapeDataString(releaseTag)}/{Uri.EscapeDataString(name)}");
            Add(MirrorBase + Uri.EscapeDataString(name));
        }

        return urls;

        void Add(string? url)
        {
            if (!string.IsNullOrEmpty(url) && IsTrustedInstallerUrl(url, tag)
                && !urls.Contains(url, StringComparer.Ordinal))
            {
                urls.Add(url);
            }
        }
    }

    internal static string SourceLabel(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && string.Equals(uri.Host, "app.bkerp.cn", StringComparison.OrdinalIgnoreCase)
            ? "国内更新点"
            : "GitHub";

    private static bool HasCleanPath(string path, string prefix)
    {
        if (!path.StartsWith(prefix, StringComparison.Ordinal) || path.Length == prefix.Length)
        {
            return false;
        }

        foreach (var part in path[prefix.Length..].Split('/'))
        {
            if (part.Length == 0 || part is "." or "..")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>本机这份的版本号，取 SDK 拼在 InformationalVersion 的 '+' 之前那一段。</summary>
    public static string CurrentVersion()
    {
        var informational = ReadInformationalVersion();
        var plus = informational.IndexOf('+');
        return plus < 0 ? informational : informational[..plus];
    }

    /// <summary>启动日志里记的版本：版本号加源码提交号前 7 位（没有提交号就只有版本号）。</summary>
    public static string CurrentBuild() => FormatBuild(ReadInformationalVersion());

    internal static string FormatBuild(string informational)
    {
        var plus = informational.IndexOf('+');
        if (plus < 0)
        {
            return informational;
        }

        var version = informational[..plus];
        var commit = informational[(plus + 1)..];
        return commit.Length == 0 ? version : $"{version}（源码 {commit[..Math.Min(7, commit.Length)]}）";
    }

    private static string ReadInformationalVersion() => typeof(UpdateChecker).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    public static async Task<Result> CheckAsync()
    {
        var current = CurrentVersion();
        var mirror = await TryCheckAsync(MirrorLatestUrl, current, mirror: true, "application/json").ConfigureAwait(false);
        if (HasInstaller(mirror.Result))
        {
            return mirror.Result!;
        }

        // 国内更新点读到了版本号却没给可校验的安装包时不能就这么定案：
        // 那条结果只能拿来说「有新版」，自动更新会用不了（1.1.33 卡在「每天提示有新版、从不动手」就是这么来的）。
        // 再问一次 GitHub，谁能给出可校验的安装包就用谁；两边都没有才退回「只有版本号」的那条。
        var github = await TryCheckAsync(GitHubLatestUrl, current, mirror: false, "application/vnd.github+json").ConfigureAwait(false);
        return ChooseResult(mirror.Result, github.Result, current, mirror.Error, github.Error);
    }

    /// <summary>多个更新源汇到一处时的取舍：先要能自动装的那条，都没有才报「知道有新版但装不了」。</summary>
    internal static Result ChooseResult(Result? mirror, Result? github, string current, string mirrorError, string githubError)
    {
        if (HasInstaller(mirror))
        {
            return mirror!;
        }

        if (HasInstaller(github))
        {
            return github!;
        }

        return mirror ?? github ?? Fail(current, $"国内更新点：{mirrorError}；GitHub：{githubError}");
    }

    /// <summary>这条结果能不能拿来自动更新：不是新版当然算（不用装），是新版就得带上验过摘要的安装包。</summary>
    private static bool HasInstaller(Result? result) =>
        result is { } found && (found.State != UpdateState.Newer || found.Installer is not null);

    private static async Task<(Result? Result, string Error)> TryCheckAsync(
        string url, string current, bool mirror, string accept)
    {
        var name = mirror ? "国内更新点" : "GitHub";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("BobIme");
            request.Headers.Accept.ParseAdd(accept);
            using var response = await Http.SendAsync(request).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (null, $"{name}回了 {(int)response.StatusCode} {response.ReasonPhrase}。");
            }

            var info = ReleaseInfo.FromJson(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            // 页面地址要拿去开浏览器，只认国内更新点页面或本仓库 Releases；标签认不出成形版本号也别当成新版。
            if (info is null || !IsTrustedReleaseUrl(info.Url) || !ReleaseInfo.IsVersion(info.Tag))
            {
                return (null, mirror ? "读不出国内更新点的最新版本号。" : "读不出最新版本号。");
            }

            // 安装包附件再验一遍：文件名要和标签对得上，下载地址必须是国内更新点目录或本仓库的 Release 附件，摘要得是 64 位十六进制。
            var installer = VerifiedInstaller(info.Installer, info.Tag);

            return (new Result(
                ReleaseInfo.Compare(info.Tag, current) > 0 ? UpdateState.Newer : UpdateState.UpToDate,
                current,
                info.Tag,
                info.Url,
                "")
            {
                Installer = installer,
            }, "");
        }
        catch (Exception ex)
        {
            return (null, $"{name}请求失败：{ex.Message}");
        }
    }

    /// <summary>解析出来的附件还要过一遍白名单：名称对应标签、摘要已是 64 位十六进制、下载地址可信。</summary>
    internal static ReleaseAsset? VerifiedInstaller(ReleaseAsset? installer, string? tag) =>
        installer is { } asset
        && string.Equals(asset.Name, ReleaseInfo.InstallerName(tag), StringComparison.OrdinalIgnoreCase)
        && ReleaseInfo.IsSha256(asset.Sha256)
        && IsTrustedInstallerUrl(asset.Url, tag)
            ? asset
            : null;

    private static Result Fail(string current, string detail) => new(UpdateState.Failed, current, "", "", detail);
}
