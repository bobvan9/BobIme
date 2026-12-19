namespace BobIme.Shell.Speech;

/// <summary>
/// 语音输入能不能启用：本机要有麦克风，并且填过豆包语音识别的 API Key，两样缺一不可。
/// 设置页和托盘菜单都按这一条判，缺了就置灰不让勾。
/// </summary>
public static class VoiceAvailability
{
    /// <summary>缺的那几样，空串表示可以启用；有缺的拿来拼提示，后面接「，无法启用语音输入」。</summary>
    public static string BlockReason(bool hasMicrophone, string? apiKey)
    {
        var noMic = !hasMicrophone;
        var noKey = string.IsNullOrWhiteSpace(apiKey);
        return (noMic, noKey) switch
        {
            (true, true) => "电脑上没有找到麦克风，还没填豆包语音识别的 API Key",
            (true, false) => "电脑上没有找到麦克风",
            (false, true) => "还没填豆包语音识别的 API Key",
            _ => "",
        };
    }

    public static bool CanEnable(bool hasMicrophone, string? apiKey) => BlockReason(hasMicrophone, apiKey).Length == 0;
}
