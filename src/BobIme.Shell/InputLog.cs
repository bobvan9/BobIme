namespace BobIme.Shell;

/// <summary>
/// 输入闸门的排查日志：前台切换、闸门开关、焦点询问的判定和超时放行、单敲切档，按天写到
/// <c>%APPDATA%\BobIme\input-2026-12-19.log</c>（和 settings.json 同目录）。
/// 只记窗口描述、闸门状态和判定结果，不记敲了哪些字，绝不含任何 Key；
/// 单日超过 256 KB 时挪成同日期 .old.log，只保留最近 7 天；写不进去也不影响输入。
/// </summary>
internal static class InputLog
{
    internal const long MaxBytes = 256 * 1024;
    internal const int KeepDays = 7;

    private static string BasePath => CredentialFile.PathOf("input.log");

    public static string FilePathFor(DateTime day) => FileLog.DatedPath(BasePath, day);

    public static void Write(string message)
    {
        try
        {
            FileLog.AppendDated(BasePath, MaxBytes, KeepDays, message, DateTime.Now);
        }
        catch (Exception)
        {
            // 日志只是排查用，写不进去不能让输入跟着坏。
        }
    }
}
