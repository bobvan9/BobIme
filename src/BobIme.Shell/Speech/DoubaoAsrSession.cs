using System.Net.WebSockets;

namespace BobIme.Shell.Speech;

/// <summary>
/// 跟豆包流式语音识别的一条 WebSocket 连接：发 JSON 请求头加音频帧，收带序号的响应帧。
/// 协议分帧在 <see cref="AsrProtocol"/> 里，这里只管连接和收发。
/// </summary>
internal sealed class DoubaoAsrSession : IAsyncDisposable
{
    /// <summary>一句话识别：说完再传，服务端收齐最后一包后一次给全文，适合 60 秒内的一句话。</summary>
    public const string WholeEndpoint = "wss://openspeech.bytedance.com/api/v3/sauc/bigmodel_nostream";

    /// <summary>实时语音识别（双向流式优化版）：边说边传边出结果。</summary>
    public const string LiveEndpoint = "wss://openspeech.bytedance.com/api/v3/sauc/bigmodel_async";

    private readonly ClientWebSocket _ws = new();
    private readonly byte[] _buffer = new byte[16 * 1024];
    private int _nextSequence = 1;

    private DoubaoAsrSession()
    {
        // 连接被拒时能拿到 HTTP 状态码，好把 401/403/404 翻成人话。
        _ws.Options.CollectHttpResponseDetails = true;
        _ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
    }

    public static async Task<DoubaoAsrSession> ConnectAsync(
        string endpoint, string apiKey, string resourceId, string requestJson, CancellationToken ct)
    {
        var session = new DoubaoAsrSession();
        try
        {
            session._ws.Options.SetRequestHeader("X-Api-Key", apiKey);
            session._ws.Options.SetRequestHeader("X-Api-Resource-Id", resourceId);
            session._ws.Options.SetRequestHeader("X-Api-Request-Id", Guid.NewGuid().ToString());
            await session._ws.ConnectAsync(new Uri(endpoint), ct).ConfigureAwait(false);
            await session.SendAsync(AsrProtocol.BuildFullClientRequest(requestJson, session._nextSequence++), ct)
                .ConfigureAwait(false);
            return session;
        }
        catch (WebSocketException) when (!ct.IsCancellationRequested)
        {
            var message = AsrErrors.DescribeConnectStatus((int)session._ws.HttpStatusCode);
            await session.DisposeAsync().ConfigureAwait(false);
            throw new AsrException(0, message);
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>发一段 PCM；<paramref name="last"/> 为真时告诉服务端音频到此为止。</summary>
    public Task SendAudioAsync(ReadOnlyMemory<byte> pcm, bool last, CancellationToken ct) =>
        _ws.SendAsync(AsrProtocol.BuildAudioPacket(pcm.Span, _nextSequence++, last).AsMemory(), WebSocketMessageType.Binary, true, ct).AsTask();

    /// <summary>收一条完整响应；对端把连接关了返回 <c>null</c>。</summary>
    public async Task<AsrUpdate?> ReceiveAsync(CancellationToken ct)
    {
        using var message = new MemoryStream();
        while (true)
        {
            var result = await _ws.ReceiveAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            message.Write(_buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                break;
            }
        }

        var bytes = message.GetBuffer().AsSpan(0, (int)message.Length);
        try
        {
            return AsrProtocol.Parse(bytes);
        }
        catch (AsrException ex)
        {
            var head = bytes[..Math.Min(bytes.Length, 64)];
            VoiceLog.Write($"响应解析失败：{ex.Message}，整帧 {bytes.Length} 字节，前 {head.Length} 字节 {Convert.ToHexString(head)}");
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
                await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException)
        {
        }

        _ws.Dispose();
    }

    private Task SendAsync(byte[] frame, CancellationToken ct) =>
        _ws.SendAsync(frame.AsMemory(), WebSocketMessageType.Binary, true, ct).AsTask();
}
