namespace BobIme.Shell.Translate;

/// <summary>截图翻译等待阶段：本机识别文字、已发出请求等响应，或已收到响应并累计了译文字符数。</summary>
internal enum TranslateWaitPhase
{
    None = 0,
    Recognizing = 1,
    WaitingResponse = 2,
    Receiving = 3,
}

/// <summary>等待进度：阶段、接收字数，以及服务名（豆包 / 微软翻译 / 讯飞机器翻译）；服务名缺省按豆包。</summary>
internal readonly record struct TranslateWaitProgress(TranslateWaitPhase Phase, int ReceivedChars, string? Service = null);
