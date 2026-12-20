using System.Net.Sockets;

namespace BobIme.Shell.Translate;

/// <summary>
/// 本机翻译接口的起停：按「启用翻译」+「开放本机翻译接口」和端口，起停 <see cref="TranslateApiServer"/>。
/// 只在设置真的改了开关或端口时才重新启动；启动失败（端口被占、令牌文件写不进去）只记翻译日志并把原因放进
/// <see cref="Notice"/>，不影响程序其他功能。
/// </summary>
internal sealed class TranslateApiHost : IDisposable
{
    private readonly Func<TranslateChoice> _defaultChoice;
    private readonly Func<TranslateChoice, string> _missingNotice;
    private readonly Func<TranslateChoice, string, string, CancellationToken, Task<TranslateOutcome>> _translate;
    private readonly Func<string> _loadToken;
    private TranslateApiServer? _server;
    private int _port;
    private bool _disposed;

    /// <param name="defaultChoice">设置里当前选中的引擎。</param>
    /// <param name="missingNotice">某个引擎缺什么凭据，齐了返回空串。</param>
    /// <param name="translate">按引擎翻译一段文字。</param>
    /// <param name="loadToken">读或生成本机令牌；默认走 <see cref="TranslateApiToken"/>。</param>
    public TranslateApiHost(
        Func<TranslateChoice> defaultChoice,
        Func<TranslateChoice, string> missingNotice,
        Func<TranslateChoice, string, string, CancellationToken, Task<TranslateOutcome>> translate,
        Func<string>? loadToken = null)
    {
        _defaultChoice = defaultChoice;
        _missingNotice = missingNotice;
        _translate = translate;
        _loadToken = loadToken ?? (() => TranslateApiToken.LoadOrCreate());
    }

    /// <summary>最近一次启动失败的原因；正在监听、或本来就没开时是 null。</summary>
    public string? Notice { get; private set; }

    /// <summary>正在监听的端口；没在监听是 0。</summary>
    public int ActivePort => _server?.Port ?? 0;

    /// <summary>界面线程调用：按开关和端口起停接口。关掉就立刻停止监听；端口没变且已经在监听时不重启。</summary>
    public void Configure(bool enabled, int port)
    {
        if (_disposed)
        {
            return;
        }

        if (!enabled)
        {
            Stop();
            Notice = null;
            return;
        }

        if (_server is not null && _port == port)
        {
            return;
        }

        Stop();
        try
        {
            var server = new TranslateApiServer(port, _loadToken(), _defaultChoice, _missingNotice, _translate);
            server.Start();
            _server = server;
            _port = port;
            Notice = null;
            TranslateLog.Write($"翻译 API 已启动：http://127.0.0.1:{server.Port}/v1/");
        }
        catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            var hint = ex is SocketException ? $"（端口 {port} 可能被别的程序占用，换一个端口再试）" : "";
            Notice = $"本机翻译接口没能启动：{ex.Message}{hint}";
            TranslateLog.Write($"翻译 API 启动失败（端口 {port}）：{ex.GetType().Name} {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }

    private void Stop()
    {
        if (_server is null)
        {
            return;
        }

        var port = _server.Port;
        _server.Dispose();
        _server = null;
        _port = 0;
        TranslateLog.Write($"翻译 API 已停止（原端口 {port}）");
    }
}
