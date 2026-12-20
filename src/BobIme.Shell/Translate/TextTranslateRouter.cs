namespace BobIme.Shell.Translate;

/// <summary>文本翻译的出口：按设置里选的云端翻译服务，交给必应网页翻译、微软翻译或讯飞机器翻译。</summary>
internal static class TextTranslateRouter
{
    public static string ProviderName(TranslateTextProvider provider) => provider switch
    {
        TranslateTextProvider.Xfyun => XfyunTranslateClient.Name,
        TranslateTextProvider.Bing => BingWebTranslateClient.Name,
        _ => MicrosoftTranslateClient.Name,
    };

    /// <summary>按所选的云端翻译服务看凭据还缺什么；齐了（或不需要凭据的必应网页翻译）返回空串。</summary>
    public static string MissingCredentialNotice(
        TranslateTextProvider provider,
        MicrosoftTranslateCredential? microsoft,
        XfyunTranslateCredential? xfyun) => provider switch
    {
        TranslateTextProvider.Xfyun => XfyunTranslateClient.MissingCredentialNoticeFor(xfyun ?? XfyunTranslateCredential.Empty),
        TranslateTextProvider.Bing => "",
        _ => MicrosoftTranslateClient.MissingCredentialNotice(microsoft ?? MicrosoftTranslateCredential.Empty),
    };

    public static Task<TranslateOutcome> TranslateAsync(
        TranslateTextProvider provider,
        string text,
        string target,
        MicrosoftTranslateCredential microsoft,
        XfyunTranslateCredential xfyun,
        string scene,
        CancellationToken ct,
        IProgress<string>? progress = null,
        Action<TranslateWaitProgress>? wait = null) =>
        provider switch
        {
            TranslateTextProvider.Xfyun => XfyunTranslateClient.TranslateTextAsync(text, target, xfyun, scene, ct, progress, wait),
            TranslateTextProvider.Bing => BingWebTranslateClient.TranslateTextAsync(text, target, scene, ct, progress, wait),
            _ => MicrosoftTranslateClient.TranslateTextAsync(text, target, microsoft, scene, ct, progress, wait),
        };
}

/// <summary>「翻译引擎」四选一：必应 / 微软 / 讯飞走本机 OCR + 云端文本翻译，豆包（火山方舟）截图直接发给视觉大模型。</summary>
internal enum TranslateChoice
{
    Bing,
    Microsoft,
    Xfyun,
    Doubao,
}

/// <summary>四种翻译引擎的名字，以及设置页下拉、翻译窗口复选框共用的换算。</summary>
internal static class TranslateEngineChoices
{
    /// <summary>固定顺序：必应、微软、讯飞、豆包。短名给翻译窗口的复选框，全名和设置页「翻译引擎」下拉一致。</summary>
    public static readonly (TranslateChoice Choice, string ShortName, string FullName)[] All =
    [
        (TranslateChoice.Bing, "必应", "必应网页翻译（免 Key）"),
        (TranslateChoice.Microsoft, "微软", "微软翻译（Azure）"),
        (TranslateChoice.Xfyun, "讯飞", "讯飞机器翻译（新）"),
        (TranslateChoice.Doubao, "豆包", "豆包（火山方舟）"),
    ];

    public static TranslateChoice ChoiceOf(AppSettings settings) =>
        ChoiceOf(settings.TranslateEngine, settings.TranslateTextProvider);

    public static TranslateChoice ChoiceOf(TranslateEngine engine, TranslateTextProvider provider) =>
        engine == TranslateEngine.Doubao ? TranslateChoice.Doubao : ChoiceOf(provider);

    public static TranslateChoice ChoiceOf(TranslateTextProvider provider) => provider switch
    {
        TranslateTextProvider.Bing => TranslateChoice.Bing,
        TranslateTextProvider.Xfyun => TranslateChoice.Xfyun,
        _ => TranslateChoice.Microsoft,
    };

    /// <summary>文本翻译服务；豆包返回 null（走豆包自己的文本模型，不在路由器里）。</summary>
    public static TranslateTextProvider? ProviderOf(TranslateChoice choice) => choice switch
    {
        TranslateChoice.Bing => TranslateTextProvider.Bing,
        TranslateChoice.Xfyun => TranslateTextProvider.Xfyun,
        TranslateChoice.Microsoft => TranslateTextProvider.Microsoft,
        _ => null,
    };

    /// <summary>翻译窗口结果卡片标题用的引擎名（不带括注）。</summary>
    public static string CardTitle(TranslateChoice choice) => choice switch
    {
        TranslateChoice.Bing => BingWebTranslateClient.Name,
        TranslateChoice.Microsoft => MicrosoftTranslateClient.Name,
        TranslateChoice.Xfyun => XfyunTranslateClient.Name,
        _ => "豆包翻译",
    };

    /// <summary>本机翻译接口里用的引擎 id：bing / microsoft / xfyun / doubao。</summary>
    public static string IdOf(TranslateChoice choice) => choice switch
    {
        TranslateChoice.Bing => "bing",
        TranslateChoice.Microsoft => "microsoft",
        TranslateChoice.Xfyun => "xfyun",
        _ => "doubao",
    };

    /// <summary>按接口里的引擎 id 找回引擎，不区分大小写、忽略两头空白。</summary>
    public static bool TryParseId(string? id, out TranslateChoice choice)
    {
        switch (id?.Trim().ToLowerInvariant())
        {
            case "bing":
                choice = TranslateChoice.Bing;
                return true;
            case "microsoft":
                choice = TranslateChoice.Microsoft;
                return true;
            case "xfyun":
                choice = TranslateChoice.Xfyun;
                return true;
            case "doubao":
                choice = TranslateChoice.Doubao;
                return true;
            default:
                choice = default;
                return false;
        }
    }
}
