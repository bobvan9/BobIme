using BobIme.Shell;

namespace BobIme.Core.Tests;

public class ReleaseInfoTests
{
    [Theory]
    [InlineData("1.1.22+abcdef1234", "1.1.22（源码 abcdef1）")]
    [InlineData("1.1.22+abc", "1.1.22（源码 abc）")]
    [InlineData("1.1.22+", "1.1.22")]
    [InlineData("1.1.22", "1.1.22")]
    public void FormatBuild_KeepsVersionAndShortCommit(string informational, string expected) =>
        Assert.Equal(expected, UpdateChecker.FormatBuild(informational));

    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("V1.2.3", "1.2.3")]
    [InlineData(" v1.2.3 ", "1.2.3")]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("v2", "2")]
    [InlineData("version-2", "version-2")]
    [InlineData("v", "v")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void NormalizeTag_OnlyStripsAVersionPrefix(string? tag, string expected) =>
        Assert.Equal(expected, ReleaseInfo.NormalizeTag(tag));

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("v1.2.3")]
    [InlineData("1.10")]
    [InlineData("0")]
    public void IsVersion_WantsEverySegmentNumeric(string tag) => Assert.True(ReleaseInfo.IsVersion(tag));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("1.2.x")]
    [InlineData("1..2")]
    [InlineData("1.2-rc1")]
    [InlineData("latest")]
    public void IsVersion_RejectsTagsThatCannotBeOrdered(string? tag) =>
        Assert.False(ReleaseInfo.IsVersion(tag));

    [Theory]
    [InlineData("v1.1.4", "1.1.4", 0)]
    [InlineData("1.1.4", "1.1.5", -1)]
    [InlineData("1.10", "1.9", 1)]
    [InlineData("v1.1.10", "1.1.9", 1)]
    [InlineData("1.2", "1.2.0", 0)]
    [InlineData("2.0", "1.99.99", 1)]
    [InlineData("1.1.4", "1.1.4.1", -1)]
    [InlineData("v0.9", "1.0", -1)]
    public void Compare_OrdersSegmentBySegmentAsNumbers(string left, string right, int expected) =>
        Assert.Equal(expected, Math.Sign(ReleaseInfo.Compare(left, right)));

    [Fact]
    public void Compare_FallsBackToTextForTagsOutsideTheRule() =>
        // 认不出来的两边退回字符串比，调用方靠 IsVersion 先把这种标签挡掉。
        Assert.True(ReleaseInfo.Compare("1.2-rc1", "1.2.0") < 0);

    [Fact]
    public void FromJson_ReadsTagAndUrlFromTheLatestRelease()
    {
        const string json = """
            {"url":"https://api.github.com/repos/bobvan9/BobIme/releases/454144897",
             "html_url":"https://github.com/bobvan9/BobIme/releases/tag/v1.1.4",
             "tag_name":"v1.1.4","name":"Bob 五笔 1.1.4","draft":false,"prerelease":false,
             "assets":[{"name":"BobIme-Setup-1.1.4.exe","digest":"sha256:e69125d4"}]}
            """;

        var info = ReleaseInfo.FromJson(json);
        Assert.Equal("v1.1.4", info!.Tag);
        Assert.Equal("https://github.com/bobvan9/BobIme/releases/tag/v1.1.4", info.Url);
        // 老响应里的摘要不合规（不到 64 位），版本信息照读，但不能拿来自动安装。
        Assert.Null(info.Installer);
    }

    [Theory]
    [InlineData("v1.1.31", "BobIme-Setup-1.1.31.exe")]
    [InlineData("1.2.3", "BobIme-Setup-1.2.3.exe")]
    [InlineData("latest", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void InstallerName_MatchesTheReleaseVersion(string? tag, string expected) =>
        Assert.Equal(expected, ReleaseInfo.InstallerName(tag));

    [Fact]
    public void NormalizeSha256_AcceptsOnlyFullSha256DigestsAndLowercasesThem()
    {
        var hex = new string('A', 64);
        Assert.Equal(new string('a', 64), ReleaseInfo.NormalizeSha256("SHA256:" + hex));
        Assert.Equal(new string('a', 64), ReleaseInfo.NormalizeSha256("  sha256:" + new string('a', 64) + "  "));

        Assert.Equal("", ReleaseInfo.NormalizeSha256("sha256:e69125d4"));
        Assert.Equal("", ReleaseInfo.NormalizeSha256("sha256:" + new string('a', 63)));
        Assert.Equal("", ReleaseInfo.NormalizeSha256("sha256:" + new string('a', 65)));
        Assert.Equal("", ReleaseInfo.NormalizeSha256("md5:" + new string('a', 64)));
        Assert.Equal("", ReleaseInfo.NormalizeSha256("sha256:" + new string('g', 64)));
        Assert.Equal("", ReleaseInfo.NormalizeSha256(""));
        Assert.Equal("", ReleaseInfo.NormalizeSha256(null));
    }

    [Fact]
    public void IsSha256_AcceptsOnlyBareSixtyFourHexDigits()
    {
        Assert.True(ReleaseInfo.IsSha256(new string('a', 64)));
        Assert.True(ReleaseInfo.IsSha256(new string('A', 64)));

        Assert.False(ReleaseInfo.IsSha256("sha256:" + new string('a', 64)));
        Assert.False(ReleaseInfo.IsSha256(new string('a', 63)));
        Assert.False(ReleaseInfo.IsSha256(new string('a', 65)));
        Assert.False(ReleaseInfo.IsSha256(new string('g', 64)));
        Assert.False(ReleaseInfo.IsSha256(""));
        Assert.False(ReleaseInfo.IsSha256(null));
    }

    [Fact]
    public void FromJson_PicksTheInstallerAssetMatchingTheTag()
    {
        var hash = new string('a', 64);
        var json = $$"""
            {"token":"",
             "html_url":"https://github.com/bobvan9/BobIme/releases/tag/v1.1.31",
             "tag_name":"v1.1.31",
             "assets":[
               {"name":"BobIme-Setup-1.1.30.exe","size":123,"digest":"sha256:{{new string('b', 64)}}","browser_download_url":"https://github.com/bobvan9/BobIme/releases/download/v1.1.30/BobIme-Setup-1.1.30.exe"},
               {"name":"BobIme-Setup-1.1.31.exe","size":45846852,"digest":"sha256:{{hash.ToUpperInvariant()}}","browser_download_url":"https://github.com/bobvan9/BobIme/releases/download/v1.1.31/BobIme-Setup-1.1.31.exe"}
             ]}
            """;

        var info = ReleaseInfo.FromJson(json);

        Assert.NotNull(info);
        Assert.Equal("v1.1.31", info!.Tag);
        Assert.NotNull(info.Installer);
        Assert.Equal("BobIme-Setup-1.1.31.exe", info.Installer!.Name);
        Assert.Equal("https://github.com/bobvan9/BobIme/releases/download/v1.1.31/BobIme-Setup-1.1.31.exe", info.Installer.Url);
        Assert.Equal(hash, info.Installer.Sha256);
        Assert.Equal(45846852, info.Installer.Size);
    }

    [Theory]
    [InlineData("""{"name":"BobIme-Setup-1.1.30.exe","digest":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","browser_download_url":"https://github.com/bobvan9/BobIme/releases/download/v1.1.30/BobIme-Setup-1.1.30.exe"}""")]
    [InlineData("""{"name":"BobIme-Setup-1.1.4.exe","digest":"sha256:short","browser_download_url":"https://github.com/bobvan9/BobIme/releases/download/v1.1.4/BobIme-Setup-1.1.4.exe"}""")]
    [InlineData("""{"name":"BobIme-Setup-1.1.4.exe","digest":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""")]
    [InlineData("""{"name":"BobIme-Setup-1.1.4.exe","browser_download_url":"https://github.com/bobvan9/BobIme/releases/download/v1.1.4/BobIme-Setup-1.1.4.exe"}""")]
    [InlineData("""{"name":"BobIme-Setup-1.1.4.exe","digest":"md5:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","browser_download_url":"https://github.com/bobvan9/BobIme/releases/download/v1.1.4/BobIme-Setup-1.1.4.exe"}""")]
    [InlineData("""{"name":123,"digest":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","browser_download_url":"https://github.com/bobvan9/BobIme/releases/download/v1.1.4/BobIme-Setup-1.1.4.exe"}""")]
    public void FromJson_LeavesInstallerNullWhenTheMatchingAssetIsNotUsable(string assetJson)
    {
        var json = $$"""
            {"html_url":"https://github.com/bobvan9/BobIme/releases/tag/v1.1.4",
             "tag_name":"v1.1.4","assets":[{{assetJson}}]}
            """;

        var info = ReleaseInfo.FromJson(json);

        Assert.NotNull(info);
        Assert.Null(info!.Installer);
    }

    [Theory]
    [InlineData("""{"html_url":"https://github.com/bobvan9/BobIme/releases/tag/v1.1.4","tag_name":"v1.1.4"}""")]
    [InlineData("""{"html_url":"https://github.com/bobvan9/BobIme/releases/tag/v1.1.4","tag_name":"v1.1.4","assets":{}}""")]
    [InlineData("""{"html_url":"https://github.com/bobvan9/BobIme/releases/tag/v1.1.4","tag_name":"v1.1.4","assets":[null,"nope",3]}""")]
    [InlineData("""{"html_url":"https://github.com/bobvan9/BobIme/releases/tag/v1.1.4","tag_name":"v1.1.4","assets":[{"name":"BobIme-Setup-1.1.4.exe"}]}""")]
    public void FromJson_ToleratesMissingOrMalformedAssets(string json)
    {
        var info = ReleaseInfo.FromJson(json);

        Assert.NotNull(info);
        Assert.Null(info!.Installer);
    }

    [Theory]
    [InlineData("https://github.com/bobvan9/BobIme/releases/download/v1.1.31/BobIme-Setup-1.1.31.exe", true)]
    [InlineData("https://github.com/bobvan9/BobIme/releases/download/v1.1.31/BobIme-Setup-1.1.31.exe?token=x", true)]
    [InlineData("https://app.bkerp.cn/bobime/BobIme-Setup-1.1.31.exe", true)]
    [InlineData("https://app.bkerp.cn/bobime/BobIme-Setup-1.1.31.exe?v=1", true)]
    [InlineData("http://github.com/bobvan9/BobIme/releases/download/v1.1.31/BobIme-Setup-1.1.31.exe", false)]
    [InlineData("https://github.com/other/BobIme/releases/download/v1.1.31/BobIme-Setup-1.1.31.exe", false)]
    [InlineData("https://evil.example/bobvan9/BobIme/releases/download/v1.1.31/BobIme-Setup-1.1.31.exe", false)]
    [InlineData("https://github.com/bobvan9/BobIme/releases/tag/v1.1.31", false)]
    [InlineData("https://github.com/bobvan9/BobIme/releases/download/../../evil.exe", false)]
    [InlineData("http://app.bkerp.cn/bobime/BobIme-Setup-1.1.31.exe", false)]
    [InlineData("https://app.bkerp.cn/bkcad/BobIme-Setup-1.1.31.exe", false)]
    [InlineData("https://app.bkerp.cn/bobime/../evil.exe", false)]
    [InlineData("https://evil.example/bobime/BobIme-Setup-1.1.31.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void UpdateChecker_OnlyTrustsOfficialMirrorAndRepositoryReleaseDownloads(string? url, bool expected) =>
        Assert.Equal(expected, UpdateChecker.IsTrustedDownloadUrl(url));

    [Theory]
    [InlineData("https://app.bkerp.cn/bobime/", true)]
    [InlineData("https://github.com/bobvan9/BobIme/releases/tag/v1.1.31", true)]
    [InlineData("https://github.com/bobvan9/BobIme/releases/latest", true)]
    [InlineData("https://app.bkerp.cn/bobime", false)]
    [InlineData("https://app.bkerp.cn/bobime/latest.json", false)]
    [InlineData("https://app.bkerp.cn/bobime/?x=1", false)]
    [InlineData("http://app.bkerp.cn/bobime/", false)]
    [InlineData("https://evil.example/bobime/", false)]
    [InlineData("https://github.com/other/BobIme/releases/tag/v1.1.31", false)]
    [InlineData("https://github.com/bobvan9/BobIme", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void UpdateChecker_OnlyTrustsMirrorPageAndRepositoryReleasesPage(string? url, bool expected) =>
        Assert.Equal(expected, UpdateChecker.IsTrustedReleaseUrl(url));

    [Theory]
    [InlineData("v1.1.31", "https://app.bkerp.cn/bobime/BobIme-Setup-1.1.31.exe", true)]
    [InlineData("v1.1.31", "https://app.bkerp.cn/bobime/BobIme-Setup-1.1.30.exe", false)]
    [InlineData("v1.1.31", "https://app.bkerp.cn/bobime/other.exe", false)]
    [InlineData("v1.1.31", "https://github.com/bobvan9/BobIme/releases/download/v1.1.31/BobIme-Setup-1.1.31.exe", true)]
    [InlineData("not-a-version", "https://app.bkerp.cn/bobime/BobIme-Setup-1.1.31.exe", false)]
    public void UpdateChecker_OnlyAcceptsExactMirrorInstallerPathForTheVersion(
        string tag, string url, bool expected) =>
        Assert.Equal(expected, UpdateChecker.IsTrustedInstallerUrl(url, tag));

    [Fact]
    public void DownloadSources_PrefersMirrorThenGitHubWhenFeedUsesTheMirror()
    {
        var asset = new ReleaseAsset(
            "BobIme-Setup-1.1.31.exe",
            "https://app.bkerp.cn/bobime/BobIme-Setup-1.1.31.exe",
            new string('a', 64),
            45846852);

        var sources = UpdateChecker.DownloadSources(asset, "v1.1.31");

        Assert.Equal(
            [
                "https://app.bkerp.cn/bobime/BobIme-Setup-1.1.31.exe",
                "https://github.com/bobvan9/BobIme/releases/download/v1.1.31/BobIme-Setup-1.1.31.exe",
            ],
            sources);
    }

    [Fact]
    public void DownloadSources_PrefersGitHubThenMirrorWhenFeedFallsBackToGitHub()
    {
        var asset = new ReleaseAsset(
            "BobIme-Setup-1.1.31.exe",
            "https://github.com/bobvan9/BobIme/releases/download/v1.1.31/BobIme-Setup-1.1.31.exe",
            new string('a', 64),
            45846852);

        var sources = UpdateChecker.DownloadSources(asset, "v1.1.31");

        Assert.Equal(
            [
                "https://github.com/bobvan9/BobIme/releases/download/v1.1.31/BobIme-Setup-1.1.31.exe",
                "https://app.bkerp.cn/bobime/BobIme-Setup-1.1.31.exe",
            ],
            sources);
    }

    [Fact]
    public void DownloadSources_KeepsOnlyTrustedUrls()
    {
        var asset = new ReleaseAsset(
            "BobIme-Setup-1.1.31.exe",
            "https://evil.example/BobIme-Setup-1.1.31.exe",
            new string('a', 64),
            45846852);

        var sources = UpdateChecker.DownloadSources(asset, "v1.1.31");

        Assert.Equal(
            [
                "https://github.com/bobvan9/BobIme/releases/download/v1.1.31/BobIme-Setup-1.1.31.exe",
                "https://app.bkerp.cn/bobime/BobIme-Setup-1.1.31.exe",
            ],
            sources);
    }

    [Fact]
    public void FromJson_ReadsTheDomesticMirrorFeedWithDigest()
    {
        var hash = new string('c', 64);
        var json = $$"""
            {"html_url":"https://app.bkerp.cn/bobime/",
             "tag_name":"v1.1.31",
             "name":"Bob 五笔 1.1.31",
             "body":"移除翻译功能，保留语音输入",
             "assets":[{"name":"BobIme-Setup-1.1.31.exe","size":45846852,
               "digest":"sha256:{{hash}}",
               "browser_download_url":"https://app.bkerp.cn/bobime/BobIme-Setup-1.1.31.exe"}]}
            """;

        var info = ReleaseInfo.FromJson(json);

        Assert.NotNull(info);
        Assert.Equal("v1.1.31", info!.Tag);
        Assert.Equal("https://app.bkerp.cn/bobime/", info.Url);
        Assert.NotNull(info.Installer);
        Assert.Equal("https://app.bkerp.cn/bobime/BobIme-Setup-1.1.31.exe", info.Installer!.Url);
        Assert.Equal(hash, info.Installer.Sha256);
        Assert.Equal(45846852, info.Installer.Size);
    }

    [Fact]
    public void VerifiedInstaller_AcceptsTheMirrorFeedInstallerAfterDigestNormalization()
    {
        var hash = new string('c', 64);
        var json = $$"""
            {"html_url":"https://app.bkerp.cn/bobime/",
             "tag_name":"v1.1.34",
             "assets":[{"name":"BobIme-Setup-1.1.34.exe","size":45876072,
               "digest":"sha256:{{hash}}",
               "browser_download_url":"https://app.bkerp.cn/bobime/BobIme-Setup-1.1.34.exe"}]}
            """;

        var info = ReleaseInfo.FromJson(json)!;

        // 解析时摘要已经从 sha256:<hex> 归一成裸十六进制，二次校验不能再要求 sha256: 前缀。
        Assert.NotNull(info.Installer);
        Assert.Equal(hash, info.Installer!.Sha256);
        var verified = UpdateChecker.VerifiedInstaller(info.Installer, info.Tag);
        Assert.NotNull(verified);
        Assert.Equal(info.Installer.Url, verified!.Url);
        Assert.Equal(hash, verified.Sha256);
    }

    [Theory]
    [InlineData("not-a-hash")]
    [InlineData("sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void VerifiedInstaller_RejectsUnnormalizedOrMalformedDigest(string digest)
    {
        var asset = new ReleaseAsset(
            "BobIme-Setup-1.1.34.exe",
            "https://app.bkerp.cn/bobime/BobIme-Setup-1.1.34.exe",
            digest,
            45876072);

        Assert.Null(UpdateChecker.VerifiedInstaller(asset, "v1.1.34"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json at all")]
    [InlineData("[1,2]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"tag_name":"v1.2.3"}""")]
    [InlineData("""{"html_url":"https://github.com/x/y"}""")]
    [InlineData("""{"tag_name":null,"html_url":null}""")]
    [InlineData("""{"tag_name":"","html_url":"https://github.com/x/y"}""")]
    [InlineData("""{"tag_name":123,"html_url":["https://github.com/x/y"]}""")]
    public void FromJson_ReturnsNullWhenTheAnswerIsNotUsable(string json) =>
        Assert.Null(ReleaseInfo.FromJson(json));

    [Fact]
    public void FromJson_AcceptsNullWithoutThrowing() => Assert.Null(ReleaseInfo.FromJson(null));
}
