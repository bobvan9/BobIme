using System.Security.Cryptography;

namespace BobIme.Shell.Translate;

/// <summary>
/// 本机翻译接口的访问令牌：首次开启接口时生成一段 48 位随机十六进制串，存在 <c>%APPDATA%\BobIme\translate-api-token.txt</c>；
/// 同一台机器上的调用方（如 BkCAD）读这个文件，把内容放进请求头 <c>X-BobIme-Token</c>。
/// </summary>
internal static class TranslateApiToken
{
    public const int Bytes = 24;

    public static string FilePath => CredentialFile.PathOf("translate-api-token.txt");

    /// <summary>读已有的令牌；文件不存在或为空就生成一份写进去。写不进去抛 IOException / UnauthorizedAccessException，由调用方记日志。</summary>
    public static string LoadOrCreate(string? path = null)
    {
        path ??= FilePath;
        var existing = CredentialFile.Load(path);
        if (existing.Length > 0)
        {
            return existing;
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(Bytes)).ToLowerInvariant();
        CredentialFile.Save(token, path);
        return token;
    }
}
