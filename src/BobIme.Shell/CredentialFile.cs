using System.Text;

namespace BobIme.Shell;

/// <summary>
/// 凭据文件（语音、豆包翻译、微软翻译、讯飞机器翻译各一份）：一家一个文件放在 <c>%APPDATA%\BobIme\</c> 下，
/// 不写进 settings.json，不随导出配置带走，导入别人的配置也不会把 Key 盖掉。
/// </summary>
internal static class CredentialFile
{
    public static string PathOf(string fileName) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BobIme", fileName);

    public static string Load(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>空串等于清掉 Key：文件直接删掉，不留一份空壳。</summary>
    public static void Save(string? key, string path)
    {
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
