using System.Text.Json;

namespace BobIme.Shell.Translate;

/// <summary>
/// 讯飞机器翻译（新）的凭据：应用的 APPID、APIKey、APISecret，一起存在
/// <c>%APPDATA%\BobIme\translate-xfyun.txt</c>（JSON），和别的凭据、settings.json 分开。
/// </summary>
public sealed record XfyunTranslateCredential
{
    public static readonly XfyunTranslateCredential Empty = new();

    public string AppId { get; init; } = "";

    public string ApiKey { get; init; } = "";

    public string ApiSecret { get; init; } = "";

    public static string FilePath => CredentialFile.PathOf("translate-xfyun.txt");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public XfyunTranslateCredential Clean() => new()
    {
        AppId = AppId?.Trim() ?? "",
        ApiKey = ApiKey?.Trim() ?? "",
        ApiSecret = ApiSecret?.Trim() ?? "",
    };

    public static XfyunTranslateCredential Load(string? path = null)
    {
        var raw = CredentialFile.Load(path ?? FilePath);
        if (raw.Length == 0)
        {
            return Empty;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<XfyunTranslateCredential>(raw, Json);
            return parsed?.Clean() ?? Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    /// <summary>三项都空等于清掉凭据：文件直接删掉，不留一份空壳。</summary>
    public static void Save(XfyunTranslateCredential? credential, string? path = null)
    {
        var clean = (credential ?? Empty).Clean();
        var target = path ?? FilePath;
        if (clean.AppId.Length == 0 && clean.ApiKey.Length == 0 && clean.ApiSecret.Length == 0)
        {
            if (File.Exists(target))
            {
                File.Delete(target);
            }

            return;
        }

        CredentialFile.Save(JsonSerializer.Serialize(clean, Json), target);
    }
}
