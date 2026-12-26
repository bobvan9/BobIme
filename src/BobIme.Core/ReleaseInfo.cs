using System.Text.Json;

namespace BobIme.Core;

/// <summary>Release 附件里自动更新要用的那一个安装包：文件名、下载地址、SHA-256（小写十六进制）和大小（字节，0 = 响应没给）。</summary>
public sealed record ReleaseAsset(string Name, string Url, string Sha256, long Size);

/// <summary>
/// GitHub Releases 或国内更新点 <c>latest.json</c> 那条「最新一版」记录里要用到的几项。解析和版本比法都是纯函数，
/// 网络调用留在界面层，这样这一段不用真连更新源也能单测。
/// </summary>
public sealed record ReleaseInfo(string Tag, string Url)
{
    /// <summary>与标签版本号精确对应的安装包；没挂、缺校验信息或摘要格式不对时为 null。</summary>
    public ReleaseAsset? Installer { get; init; }

    /// <summary>Release 里约定的安装包文件名：<c>BobIme-Setup-{版本}.exe</c>；标签不是成形版本号时返回空串。</summary>
    public static string InstallerName(string? tag) =>
        IsVersion(tag) ? $"BobIme-Setup-{NormalizeTag(tag)}.exe" : "";

    /// <summary>更新源里的 <c>digest</c> 形如 <c>sha256:&lt;64 位十六进制&gt;</c>；合格就归一成小写十六进制，否则返回空串。</summary>
    public static string NormalizeSha256(string? digest)
    {
        const string prefix = "sha256:";
        var text = (digest ?? "").Trim();
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }

        var hex = text[prefix.Length..];
        return IsSha256(hex) ? hex.ToLowerInvariant() : "";
    }

    /// <summary>去掉前缀后的裸 64 位十六进制摘要；<see cref="ReleaseAsset.Sha256"/> 在解析时已归一成这种形式。</summary>
    public static bool IsSha256(string? hex)
    {
        var text = (hex ?? "").Trim();
        return text.Length == 64 && text.All(char.IsAsciiHexDigit);
    }

    /// <summary>去掉开头的 <c>v</c> 和两边空白；后面紧跟数字才算版本号前缀。</summary>
    public static string NormalizeTag(string? tag)
    {
        var text = (tag ?? "").Trim();
        return text.Length > 1 && (text[0] == 'v' || text[0] == 'V') && char.IsAsciiDigit(text[1])
            ? text[1..]
            : text;
    }

    /// <summary>点分段、每段都是纯数字才算一个能比的版本号；认不出来的交给调用方判，别拿它当「有新版」。</summary>
    public static bool IsVersion(string? tag)
    {
        var text = NormalizeTag(tag);
        return text.Length > 0 && text.Split('.').All(part => part.Length > 0 && part.All(char.IsAsciiDigit));
    }

    /// <summary>
    /// 按点分段逐段比数字，段数不足当 0。任何一边不是成形的版本号就整串按字符串比，
    /// 所以调用方要先用 <see cref="IsVersion"/> 把认不出来的挡掉。
    /// </summary>
    public static int Compare(string? left, string? right)
    {
        var a = NormalizeTag(left);
        var b = NormalizeTag(right);
        if (!IsVersion(a) || !IsVersion(b))
        {
            return string.CompareOrdinal(a, b);
        }

        var parts = (a.Split('.'), b.Split('.'));
        for (var i = 0; i < Math.Max(parts.Item1.Length, parts.Item2.Length); i++)
        {
            var result = ComparePart(
                i < parts.Item1.Length ? parts.Item1[i] : "0",
                i < parts.Item2.Length ? parts.Item2[i] : "0");
            if (result != 0)
            {
                return result;
            }
        }

        return 0;
    }

    /// <summary>段内全是数字，先去掉前导零再比长度、最后按字典比：等价于比数值，还不用担心几位数溢出。</summary>
    private static int ComparePart(string left, string right)
    {
        var x = left.TrimStart('0');
        var y = right.TrimStart('0');
        return x.Length != y.Length ? (x.Length < y.Length ? -1 : 1) : string.CompareOrdinal(x, y);
    }

    /// <summary>
    /// 读 <c>tag_name</c> 和 <c>html_url</c>，并从 <c>assets</c> 里挑出与标签版本号对应的安装包
    /// （名称必须正好是 <c>BobIme-Setup-{版本}.exe</c>，还要带合规的 sha256 摘要和下载地址）。
    /// 缺字段、类型不对、整份不是对象都算读不出来；安装包缺失不影响读出版本和页面地址，只是自动更新会跳过。
    /// </summary>
    public static ReleaseInfo? FromJson(string? json)
    {
        if (json is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var tag = ReadString(document.RootElement, "tag_name");
            var url = ReadString(document.RootElement, "html_url");
            return tag.Length > 0 && url.Length > 0
                ? new ReleaseInfo(tag, url) { Installer = ReadInstaller(document.RootElement, tag) }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ReleaseAsset? ReadInstaller(JsonElement root, string tag)
    {
        if (!IsVersion(tag) || !root.TryGetProperty("assets", out var assets)
            || assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var expected = InstallerName(tag);
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object
                || !string.Equals(ReadString(asset, "name"), expected, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var url = ReadString(asset, "browser_download_url");
            var digest = NormalizeSha256(ReadString(asset, "digest"));
            if (url.Length == 0 || digest.Length == 0)
            {
                return null;
            }

            var size = asset.TryGetProperty("size", out var sizeValue)
                && sizeValue.ValueKind == JsonValueKind.Number
                && sizeValue.TryGetInt64(out var parsed)
                ? parsed
                : 0;
            return new ReleaseAsset(expected, url, digest, size > 0 ? size : 0);
        }

        return null;
    }

    private static string ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}
