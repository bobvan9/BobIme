using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BobIme.Shell.Translate;

/// <summary>
/// 本机翻译接口：只监听 127.0.0.1 的 HTTP/1.1 JSON 服务（直接用 TcpListener，不依赖 http.sys、不需要管理员权限，
/// 也不弹防火墙），供同一台电脑上的其他软件（如 BkCAD）调用 Bob 五笔的翻译功能。
/// 路由：GET /v1/ping（不需要令牌）、GET /v1/engines、POST /v1/translate、POST /v1/translate/compare；
/// 除 ping 外每个请求都要带 <c>X-BobIme-Token</c> 头（或 <c>Authorization: Bearer</c>），令牌见 <see cref="TranslateApiToken"/>。
/// 短连接（Connection: close），请求体上限 <see cref="MaxBodyBytes"/>，只认 Content-Length，不支持分块传输。
/// 日志只记方法、路径、状态码、耗时，以及翻译时的引擎、语言、字数和结果码，不记待译文字。
/// </summary>
internal sealed class TranslateApiServer : IDisposable
{
    public const int MaxBodyBytes = 2 * 1024 * 1024;
    public const string TokenHeader = "X-BobIme-Token";
    private const int MaxHeadBytes = 16 * 1024;
    private const int ReadTimeoutSeconds = 15;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly TcpListener _listener;
    private readonly string _token;
    private readonly Func<TranslateChoice> _defaultChoice;
    private readonly Func<TranslateChoice, string> _missingNotice;
    private readonly Func<TranslateChoice, string, string, CancellationToken, Task<TranslateOutcome>> _translate;
    private readonly CancellationTokenSource _stopping = new();
    private readonly CancellationToken _stopToken;
    private bool _disposed;

    /// <param name="port">监听端口；传 0 由系统挑一个空闲端口（测试用），启动后看 <see cref="Port"/>。</param>
    /// <param name="token">非空的访问令牌。</param>
    /// <param name="defaultChoice">请求没指定引擎时用哪个。</param>
    /// <param name="missingNotice">某个引擎缺什么凭据，齐了返回空串。</param>
    /// <param name="translate">按引擎翻译一段文字。</param>
    public TranslateApiServer(
        int port,
        string token,
        Func<TranslateChoice> defaultChoice,
        Func<TranslateChoice, string> missingNotice,
        Func<TranslateChoice, string, string, CancellationToken, Task<TranslateOutcome>> translate)
    {
        _token = token ?? "";
        _defaultChoice = defaultChoice;
        _missingNotice = missingNotice;
        _translate = translate;
        _stopToken = _stopping.Token;
        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    /// <summary>实际监听的端口（构造传 0 时由系统挑），监听前是 0。</summary>
    public int Port { get; private set; }

    public void Start()
    {
        _listener.Start(64);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoopAsync);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopping.Cancel();
        try
        {
            _listener.Stop();
        }
        catch (SocketException)
        {
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stopToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stopToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (_stopToken.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(_stopToken);
                readCts.CancelAfter(TimeSpan.FromSeconds(ReadTimeoutSeconds));
                var parsed = await ReadHeadAsync(stream, readCts.Token).ConfigureAwait(false);
                if (parsed is null)
                {
                    return;
                }

                var request = ParseHead(parsed.Value.Head);
                if (request is null)
                {
                    await RespondAsync(stream, 400, ErrorJson("bad_request", "请求格式不正确"), null, _stopToken).ConfigureAwait(false);
                    return;
                }

                var (method, rawTarget, headers) = request.Value;
                var path = PathOf(rawTarget);
                var started = Environment.TickCount64;
                int status;
                string json;
                string? allow = null;
                try
                {
                    if (path == "/v1/ping")
                    {
                        if (method != "GET")
                        {
                            throw new ApiException(405, "method_not_allowed", "这个地址只接受 GET", "GET");
                        }

                        status = 200;
                        json = PingJson();
                    }
                    else if (!IsAuthorized(headers))
                    {
                        throw new ApiException(
                            401,
                            "unauthorized",
                            $"缺少或不对的 {TokenHeader} 请求头：令牌在本机文件 {TranslateApiToken.FilePath} 里");
                    }
                    else if (path == "/v1/engines")
                    {
                        if (method != "GET")
                        {
                            throw new ApiException(405, "method_not_allowed", "这个地址只接受 GET", "GET");
                        }

                        status = 200;
                        json = EnginesJson();
                    }
                    else if (path is "/v1/translate" or "/v1/translate/compare")
                    {
                        if (method != "POST")
                        {
                            throw new ApiException(405, "method_not_allowed", "这个地址只接受 POST", "POST");
                        }

                        readCts.CancelAfter(TimeSpan.FromSeconds(ReadTimeoutSeconds));
                        var body = await ReadBodyAsync(stream, parsed.Value.Leftover, headers, readCts.Token).ConfigureAwait(false);
                        json = path == "/v1/translate"
                            ? await HandleTranslateAsync(body, _stopToken).ConfigureAwait(false)
                            : await HandleCompareAsync(body, _stopToken).ConfigureAwait(false);
                        status = 200;
                    }
                    else
                    {
                        throw new ApiException(
                            404,
                            "not_found",
                            $"没有这个接口：{path}（可用 /v1/ping、/v1/engines、/v1/translate、/v1/translate/compare）");
                    }
                }
                catch (ApiException ex)
                {
                    status = ex.Status;
                    json = ErrorJson(ex.Code, ex.Message);
                    allow = ex.Allow;
                }
                catch (OperationCanceledException) when (_stopToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    TranslateLog.Write($"翻译 API 内部错误（{method} {path}）：{ex.GetType().Name} {ex.Message}");
                    status = 500;
                    json = ErrorJson("internal_error", "翻译接口内部出错，详情见翻译日志");
                }

                await RespondAsync(stream, status, json, allow, _stopToken).ConfigureAwait(false);
                TranslateLog.Write($"翻译 API：{method} {path} → {status}（{Environment.TickCount64 - started} ms）");
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                TranslateLog.Write($"翻译 API 连接出错：{ex.GetType().Name} {ex.Message}");
            }
        }
    }

    private string PingJson() => JsonSerializer.Serialize(new
    {
        Ok = true,
        App = "BobIme",
        Version = UpdateChecker.CurrentVersion(),
        Api = 1,
    }, Json);

    private string EnginesJson()
    {
        var engines = TranslateEngineChoices.All.Select(item =>
        {
            var missing = _missingNotice(item.Choice);
            return new EngineInfo(
                TranslateEngineChoices.IdOf(item.Choice),
                item.FullName,
                missing.Length == 0,
                missing.Length == 0 ? null : missing);
        }).ToList();
        var targets = new List<TargetInfo>(TranslateProtocol.Languages.Count + 1)
        {
            new(TranslateProtocol.AutoTarget, "自动（中文→英文，其他→中文）"),
        };
        targets.AddRange(TranslateProtocol.Languages.Select(language => new TargetInfo(language.Code, language.Name)));
        return JsonSerializer.Serialize(new
        {
            Default = TranslateEngineChoices.IdOf(_defaultChoice()),
            Engines = engines,
            Targets = targets,
        }, Json);
    }

    private async Task<string> HandleTranslateAsync(byte[] body, CancellationToken ct)
    {
        using var doc = ParseBody(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ApiException(400, "bad_request", "请求体必须是 JSON 对象，例如 {\"text\":\"你好\"}");
        }

        var text = ReadText(root);
        var target = ReadTarget(root);
        var engine = ReadEngine(root);
        var missing = _missingNotice(engine);
        if (missing.Length > 0)
        {
            throw new ApiException(400, "engine_unavailable", missing);
        }

        TranslateOutcome outcome;
        try
        {
            outcome = await _translate(engine, text, target, ct).ConfigureAwait(false);
        }
        catch (TranslateException ex)
        {
            throw new ApiException(502, "translate_failed", ex.Message);
        }

        var id = TranslateEngineChoices.IdOf(engine);
        TranslateLog.Write($"翻译 API：{id}，译成 {target}，{text.Length} 字 → 完成 {outcome.Translation.Length} 字（{outcome.TargetLanguage}）");
        return JsonSerializer.Serialize(new
        {
            Translation = outcome.Translation,
            Target = outcome.TargetLanguage,
            Engine = id,
            EngineName = TranslateEngineChoices.CardTitle(engine),
        }, Json);
    }

    private async Task<string> HandleCompareAsync(byte[] body, CancellationToken ct)
    {
        using var doc = ParseBody(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ApiException(400, "bad_request", "请求体必须是 JSON 对象，例如 {\"text\":\"你好\"}");
        }

        var text = ReadText(root);
        var target = ReadTarget(root);
        var engines = ReadEngines(root);
        var tasks = engines.Select(async engine =>
        {
            var missing = _missingNotice(engine);
            if (missing.Length > 0)
            {
                return CompareFailed(engine, "engine_unavailable", missing);
            }

            try
            {
                var outcome = await _translate(engine, text, target, ct).ConfigureAwait(false);
                return CompareOk(engine, outcome);
            }
            catch (TranslateException ex)
            {
                return CompareFailed(engine, "translate_failed", ex.Message);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var id = TranslateEngineChoices.IdOf(engine);
                TranslateLog.Write($"翻译 API 对照出错（{id}）：{ex.GetType().Name} {ex.Message}");
                return CompareFailed(engine, "internal_error", "翻译时发生内部错误");
            }
        }).ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        TranslateLog.Write($"翻译 API：对照 {string.Join("/", engines.Select(TranslateEngineChoices.IdOf))}，译成 {target}，{text.Length} 字");
        return JsonSerializer.Serialize(new { Results = results }, Json);
    }

    private static CompareItem CompareOk(TranslateChoice choice, TranslateOutcome outcome) => new(
        TranslateEngineChoices.IdOf(choice),
        TranslateEngineChoices.CardTitle(choice),
        true,
        outcome.Translation,
        outcome.TargetLanguage,
        null);

    private static CompareItem CompareFailed(TranslateChoice choice, string code, string message) => new(
        TranslateEngineChoices.IdOf(choice),
        TranslateEngineChoices.CardTitle(choice),
        false,
        null,
        null,
        new CompareError(code, message));

    private static JsonDocument ParseBody(byte[] body)
    {
        if (body.Length == 0)
        {
            throw new ApiException(400, "bad_request", "请求体是空的：需要 JSON 对象，例如 {\"text\":\"你好\"}");
        }

        try
        {
            return JsonDocument.Parse(body, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (JsonException)
        {
            throw new ApiException(400, "bad_request", "请求体不是合法的 JSON");
        }
    }

    private static string ReadText(JsonElement root)
    {
        if (!root.TryGetProperty("text", out var el) || el.ValueKind != JsonValueKind.String)
        {
            throw new ApiException(400, "invalid_text", "缺少 text 字段：要翻译的文字，非空字符串");
        }

        var text = el.GetString() ?? "";
        if (text.Trim().Length == 0)
        {
            throw new ApiException(400, "invalid_text", "text 不能为空");
        }

        return text;
    }

    private static string ReadTarget(JsonElement root)
    {
        if (!root.TryGetProperty("target", out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return TranslateProtocol.AutoTarget;
        }

        if (el.ValueKind != JsonValueKind.String)
        {
            throw new ApiException(400, "invalid_target", "target 要是字符串：\"auto\" 或语言代码，如 \"en\"、\"zh-Hant\"");
        }

        var raw = el.GetString()?.Trim() ?? "";
        if (raw.Length == 0 || raw.Equals(TranslateProtocol.AutoTarget, StringComparison.OrdinalIgnoreCase))
        {
            return TranslateProtocol.AutoTarget;
        }

        if (!TranslateProtocol.IsKnownLanguage(raw))
        {
            throw new ApiException(
                400,
                "invalid_target",
                $"不认识的翻译语言「{Clip(raw)}」：可用 \"auto\" 或 GET /v1/engines 的 targets 里的 code");
        }

        return TranslateProtocol.NormalizeTarget(raw);
    }

    private TranslateChoice ReadEngine(JsonElement root)
    {
        if (!root.TryGetProperty("engine", out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return _defaultChoice();
        }

        if (el.ValueKind != JsonValueKind.String)
        {
            throw new ApiException(400, "invalid_engine", "engine 要是字符串：bing / microsoft / xfyun / doubao");
        }

        var raw = el.GetString()?.Trim() ?? "";
        if (raw.Length == 0)
        {
            return _defaultChoice();
        }

        if (!TranslateEngineChoices.TryParseId(raw, out var choice))
        {
            throw new ApiException(400, "invalid_engine", $"不认识的翻译引擎「{Clip(raw)}」：可用 bing / microsoft / xfyun / doubao");
        }

        return choice;
    }

    private static List<TranslateChoice> ReadEngines(JsonElement root)
    {
        if (!root.TryGetProperty("engines", out var el) || el.ValueKind == JsonValueKind.Null)
        {
            return [.. TranslateEngineChoices.All.Select(item => item.Choice)];
        }

        if (el.ValueKind != JsonValueKind.Array)
        {
            throw new ApiException(400, "invalid_engine", "engines 要是引擎 id 的数组，如 [\"bing\",\"microsoft\"]；不写则四种都译");
        }

        var list = new List<TranslateChoice>();
        foreach (var item in el.EnumerateArray())
        {
            var raw = item.ValueKind == JsonValueKind.String ? item.GetString()?.Trim() ?? "" : "";
            if (raw.Length == 0 || !TranslateEngineChoices.TryParseId(raw, out var choice))
            {
                var shown = Clip(item.ValueKind == JsonValueKind.String ? raw : item.GetRawText());
                throw new ApiException(400, "invalid_engine", $"不认识的翻译引擎「{shown}」：可用 bing / microsoft / xfyun / doubao");
            }

            if (!list.Contains(choice))
            {
                list.Add(choice);
            }
        }

        if (list.Count == 0)
        {
            throw new ApiException(400, "invalid_engine", "engines 不能是空数组：至少给一个引擎，或整个字段省略（四种都译）");
        }

        return list;
    }

    private bool IsAuthorized(Dictionary<string, string> headers)
    {
        string? provided = null;
        if (headers.TryGetValue(TokenHeader, out var token))
        {
            provided = token;
        }

        if (string.IsNullOrEmpty(provided)
            && headers.TryGetValue("Authorization", out var authorization)
            && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            provided = authorization[7..].Trim();
        }

        if (string.IsNullOrEmpty(provided) || _token.Length == 0)
        {
            return false;
        }

        var a = Encoding.UTF8.GetBytes(provided);
        var b = Encoding.UTF8.GetBytes(_token);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static async Task<byte[]> ReadBodyAsync(
        NetworkStream stream,
        byte[] rest,
        Dictionary<string, string> headers,
        CancellationToken ct)
    {
        if (headers.TryGetValue("Transfer-Encoding", out var encoding) && !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase))
        {
            throw new ApiException(411, "length_required", "不支持分块传输：请带 Content-Length 请求头");
        }

        if (!headers.TryGetValue("Content-Length", out var lengthText)
            || !long.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var length))
        {
            throw new ApiException(411, "length_required", "缺少 Content-Length 请求头");
        }

        if (length > MaxBodyBytes)
        {
            throw new ApiException(413, "payload_too_large", $"请求体太大：上限 {MaxBodyBytes / 1024 / 1024} MB");
        }

        if (headers.TryGetValue("Expect", out var expect) && expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        var body = new byte[length];
        var have = Math.Min(rest.Length, body.Length);
        Array.Copy(rest, body, have);
        while (have < body.Length)
        {
            var read = await stream.ReadAsync(body.AsMemory(have, body.Length - have), ct).ConfigureAwait(false);
            if (read == 0)
            {
                throw new ApiException(400, "bad_request", "请求体不完整");
            }

            have += read;
        }

        return body;
    }

    private static async Task<(string Head, byte[] Leftover)?> ReadHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        using var collected = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0)
            {
                if (collected.Length == 0)
                {
                    return null;
                }

                throw new IOException("连接提前关闭");
            }

            collected.Write(chunk, 0, read);
            var span = collected.GetBuffer().AsSpan(0, (int)collected.Length);
            var end = span.IndexOf("\r\n\r\n"u8);
            if (end >= 0)
            {
                var head = Encoding.ASCII.GetString(span[..end]);
                var rest = span[(end + 4)..].ToArray();
                return (head, rest);
            }

            if (collected.Length > MaxHeadBytes)
            {
                throw new IOException("请求头过长");
            }
        }
    }

    private static (string Method, string Target, Dictionary<string, string> Headers)? ParseHead(string head)
    {
        var lines = head.Split("\r\n");
        var parts = lines[0].Split(' ');
        if (parts.Length != 3
            || parts[0].Length == 0
            || parts[1].Length == 0
            || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            return null;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0)
            {
                continue;
            }

            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                return null;
            }

            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            headers[name] = headers.TryGetValue(name, out var existing) ? existing + ", " + value : value;
        }

        return (parts[0], parts[1], headers);
    }

    private static string PathOf(string target)
    {
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
            {
                target = uri.AbsolutePath;
            }
        }

        var query = target.IndexOf('?');
        if (query >= 0)
        {
            target = target[..query];
        }

        return target.Length > 1 ? target.TrimEnd('/') : target;
    }

    private static async Task RespondAsync(NetworkStream stream, int status, string json, string? allow, CancellationToken ct)
    {
        var reason = status switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            404 => "Not Found",
            405 => "Method Not Allowed",
            411 => "Length Required",
            413 => "Payload Too Large",
            500 => "Internal Server Error",
            502 => "Bad Gateway",
            _ => "OK",
        };
        var body = Encoding.UTF8.GetBytes(json);
        var head = new StringBuilder()
            .Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n")
            .Append("Content-Type: application/json; charset=utf-8\r\n")
            .Append("Content-Length: ").Append(body.Length).Append("\r\n")
            .Append("Connection: close\r\n");
        if (allow is not null)
        {
            head.Append("Allow: ").Append(allow).Append("\r\n");
        }

        head.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), ct).ConfigureAwait(false);
        await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string ErrorJson(string code, string message) =>
        JsonSerializer.Serialize(new { Error = new { Code = code, Message = message } }, Json);

    private static string Clip(string text, int max = 40)
    {
        var oneLine = text.Replace('\r', ' ').Replace('\n', ' ');
        return oneLine.Length <= max ? oneLine : oneLine[..max] + "…";
    }

    private sealed record EngineInfo(string Id, string Name, bool Available, string? Reason);

    private sealed record TargetInfo(string Code, string Name);

    private sealed record CompareError(string Code, string Message);

    private sealed record CompareItem(
        string Engine,
        string EngineName,
        bool Ok,
        string? Translation,
        string? Target,
        CompareError? Error);

    private sealed class ApiException : Exception
    {
        public ApiException(int status, string code, string message, string? allow = null) : base(message)
        {
            Status = status;
            Code = code;
            Allow = allow;
        }

        public int Status { get; }

        public string Code { get; }

        public string? Allow { get; }
    }
}
