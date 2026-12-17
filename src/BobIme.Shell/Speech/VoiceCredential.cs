using System.Text;

namespace BobIme.Shell.Speech;

/// <summary>
/// 豆包语音的 API Key。跟 settings.json 分开存在 <c>%APPDATA%\BobIme\voice-key.txt</c>：
/// 每家用户的 Key 不一样，不随配置导出、不进安装包，导入别人的配置也不会把 Key 盖掉。
/// </summary>
public static class VoiceCredential
{
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BobIme", "voice-key.txt");

    public static string Load(string? path = null)
    {
        try
        {
            path ??= FilePath;
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>空串等于清掉 Key：文件直接删掉，不留一份空壳。</summary>
    public static void Save(string? key, string? path = null)
    {
        path ??= FilePath;
        var value = key?.Trim() ?? "";
        if (value.Length == 0)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, value, new UTF8Encoding(false));
    }
}
