namespace BobIme.Shell.Translate;

/// <summary>豆包翻译的 API Key，存在 <c>%APPDATA%\BobIme\translate-key.txt</c>，和语音的 Key、settings.json 分开（见 <see cref="CredentialFile"/>）。</summary>
public static class TranslateCredential
{
    public static string FilePath => CredentialFile.PathOf("translate-key.txt");

    public static string Load(string? path = null) => CredentialFile.Load(path ?? FilePath);

    public static void Save(string? key, string? path = null) => CredentialFile.Save(key, path ?? FilePath);
}
