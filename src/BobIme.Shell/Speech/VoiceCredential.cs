namespace BobIme.Shell.Speech;

/// <summary>
/// 豆包语音的 API Key，存在 <c>%APPDATA%\BobIme\voice-key.txt</c>，跟 settings.json 分开（见 <see cref="CredentialFile"/>）。
/// </summary>
public static class VoiceCredential
{
    public static string FilePath => CredentialFile.PathOf("voice-key.txt");

    public static string Load(string? path = null) => CredentialFile.Load(path ?? FilePath);

    public static void Save(string? key, string? path = null) => CredentialFile.Save(key, path ?? FilePath);
}
