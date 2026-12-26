namespace BobIme.Shell;

/// <summary>
/// 远程控制软件的查看窗口：里面是另一台电脑的画面，键盘要原样交给远程会话，由被控端的输入法组码。
/// 在这类窗口里组码，字母会被控制端截走，根本到不了远程页面；候选框又没有光标可跟，
/// 只能按鼠标位弹（鼠标停在左上角就弹到屏幕左上角）。
/// RustDesk 的 Flutter 界面在 UIA 里只报一个 Pane（50033）、没有 TextPattern，语义闸门拦不住它。
/// BkCad 内置的远程协助客户端是改了名的 RustDesk 1.5.5（BkRemote.exe），设置窗口不内嵌，
/// 每个远程会话是它自己的顶层窗口，所以也按程序名认。
/// 远程桌面（mstsc / msrdc）不在此列：它自己转发本地输入法的组码上屏，放行反而打不了中文。
/// 规则表里给这些程序单独写了规则时以规则表为准（比如想在 RustDesk 自己的聊天框里打中文）。
/// </summary>
public static class RemoteViewer
{
    /// <summary>查看端程序名（<see cref="WindowRule.Key"/> 折算过的名字：去扩展名、小写）。</summary>
    private static readonly string[] Names =
    [
        "rustdesk",
        "bkremote",
        "todesk",
        "anydesk",
        "sunloginclient",
        "teamviewer",
        "vncviewer",
        "tvnviewer",
        "moonlight",
        "parsecd",
    ];

    /// <summary>这个程序是不是远程控制软件的查看端；<c>rustdesk.exe</c>、<c>BkRemote.exe</c>、完整路径都算。</summary>
    public static bool IsViewer(string? exeName) => Array.IndexOf(Names, WindowRule.Key(exeName)) >= 0;
}
