using System.Text.Json;

namespace BobIme.Shell.Translate;

/// <summary>
/// 微软翻译（Azure AI Translator）的凭据：资源「密钥」和资源「区域」，一起存在
/// <c>%APPDATA%\BobIme\translate-ms.txt</c>（JSON），和豆包 Key、settings.json 分开。
/// </summary>
public sealed record MicrosoftTranslateCredential
{
    public static readonly MicrosoftTranslateCredential Empty = new();

    public string Key { get; init; } = "";

    public string Region { get; init; } = "";

    public static string FilePath => CredentialFile.PathOf("translate-ms.txt");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public MicrosoftTranslateCredential Clean() =>
        new() { Key = Key?.Trim() ?? "", Region = Region?.Trim() ?? "" };

    public static MicrosoftTranslateCredential Load(string? path = null)
    {
        var raw = CredentialFile.Load(path ?? FilePath);
        if (raw.Length == 0)
        {
            return Empty;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<MicrosoftTranslateCredential>(raw, Json);
            return parsed?.Clean() ?? Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    /// <summary>两项都空等于清掉凭据：文件直接删掉，不留一份空壳。</summary>
    public static void Save(MicrosoftTranslateCredential? credential, string? path = null)
    {
        var clean = (credential ?? Empty).Clean();
        var target = path ?? FilePath;
        if (clean.Key.Length == 0 && clean.Region.Length == 0)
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
