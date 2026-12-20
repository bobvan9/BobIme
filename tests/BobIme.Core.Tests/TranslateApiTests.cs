using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using BobIme.Shell;
using BobIme.Shell.Interop;
using BobIme.Shell.Translate;

namespace BobIme.Core.Tests;

/// <summary>
/// 本机翻译接口（给 BkCAD 等本机软件调用）：HTTP 路由、令牌、多引擎对照、请求体限制、端口起停，
/// 以及设置里的 API 开关/端口和帮助页的接口文档。
/// </summary>
public class TranslateApiTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task Ping_NeedsNoToken_ReturnsAppVersionAndApi()
    {
        using var server = StartServer();
        var ping = await SendAsync(server, HttpMethod.Get, "/v1/ping", token: null);
        Assert.Equal(HttpStatusCode.OK, ping.Status);
        Assert.Equal("application/json", ping.ContentType);
        Assert.True(ping.Body.GetProperty("ok").GetBoolean());
        Assert.Equal("BobIme", ping.Body.GetProperty("app").GetString());
        Assert.Equal(UpdateChecker.CurrentVersion(), ping.Body.GetProperty("version").GetString());
        Assert.Equal(1, ping.Body.GetProperty("api").GetInt32());

        var wrongMethod = await SendAsync(server, HttpMethod.Post, "/v1/ping", "{}");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, wrongMethod.Status);
        Assert.Equal("GET", wrongMethod.Allow);
        Assert.Equal("method_not_allowed", wrongMethod.Body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task ProtectedEndpoints_RequireToken_AcceptHeaderAndBearer()
    {
        using var server = StartServer();
        var missing = await SendAsync(server, HttpMethod.Get, "/v1/engines", token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.Status);
        var error = missing.Body.GetProperty("error");
        Assert.Equal("unauthorized", error.GetProperty("code").GetString());
        Assert.Contains("X-BobIme-Token", error.GetProperty("message").GetString());

        var wrong = await SendAsync(server, HttpMethod.Get, "/v1/engines", token: "wrong-token");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.Status);

        var header = await SendAsync(server, HttpMethod.Get, "/v1/engines");
        Assert.Equal(HttpStatusCode.OK, header.Status);

        var bearer = await SendAsync(server, HttpMethod.Get, "/v1/engines", token: "test-token", bearer: true);
        Assert.Equal(HttpStatusCode.OK, bearer.Status);

        var unknown = await SendAsync(server, HttpMethod.Get, "/v1/nope");
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        Assert.Equal("not_found", unknown.Body.GetProperty("error").GetProperty("code").GetString());

        var unknownNoToken = await SendAsync(server, HttpMethod.Get, "/v1/nope", token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownNoToken.Status);
    }

    [Fact]
    public async Task Engines_ListsDefaultAvailabilityAndTargets()
    {
        const string notice = "还没填豆包翻译（火山方舟）的 API Key";
        using var server = StartServer(
            defaultChoice: () => TranslateChoice.Microsoft,
            missing: choice => choice == TranslateChoice.Doubao ? notice : "");
        var res = await SendAsync(server, HttpMethod.Get, "/v1/engines");
        Assert.Equal(HttpStatusCode.OK, res.Status);
        Assert.Equal("microsoft", res.Body.GetProperty("default").GetString());

        var engines = res.Body.GetProperty("engines").EnumerateArray().ToList();
        Assert.Equal(["bing", "microsoft", "xfyun", "doubao"], engines.Select(e => e.GetProperty("id").GetString() ?? "").ToArray());
        Assert.Equal(
            ["必应网页翻译（免 Key）", "微软翻译（Azure）", "讯飞机器翻译（新）", "豆包（火山方舟）"],
            engines.Select(e => e.GetProperty("name").GetString() ?? "").ToArray());
        Assert.Equal([true, true, true, false], engines.Select(e => e.GetProperty("available").GetBoolean()).ToArray());
        Assert.False(engines[0].TryGetProperty("reason", out _));
        Assert.Equal(notice, engines[3].GetProperty("reason").GetString());

        var targets = res.Body.GetProperty("targets").EnumerateArray().ToList();
        Assert.Equal(33, targets.Count);
        Assert.Equal("auto", targets[0].GetProperty("code").GetString());
        Assert.Equal("自动（中文→英文，其他→中文）", targets[0].GetProperty("name").GetString());
        Assert.Contains(targets, t => t.GetProperty("code").GetString() == "en" && t.GetProperty("name").GetString() == "英语");
        Assert.Contains(targets, t => t.GetProperty("code").GetString() == "zh-Hant" && t.GetProperty("name").GetString() == "中文（繁体）");
    }

    [Fact]
    public async Task Translate_UsesEngineTargetAndText_DefaultsWhenOmitted()
    {
        var calls = new List<(TranslateChoice Choice, string Text, string Target)>();
        using var server = StartServer(
            defaultChoice: () => TranslateChoice.Microsoft,
            translate: (choice, text, target, _) =>
            {
                calls.Add((choice, text, target));
                return Task.FromResult(new TranslateOutcome($"{choice}|{target}|{text}", target == "auto" ? "en" : target));
            });

        var res = await SendAsync(server, HttpMethod.Post, "/v1/translate", """{"text":" 你好，世界 ","target":"en","engine":"xfyun"}""");
        Assert.Equal(HttpStatusCode.OK, res.Status);
        Assert.Equal("Xfyun|en| 你好，世界 ", res.Body.GetProperty("translation").GetString());
        Assert.Equal("en", res.Body.GetProperty("target").GetString());
        Assert.Equal("xfyun", res.Body.GetProperty("engine").GetString());
        Assert.Equal("讯飞机器翻译", res.Body.GetProperty("engineName").GetString());
        Assert.Equal([(TranslateChoice.Xfyun, " 你好，世界 ", "en")], calls);

        calls.Clear();
        var defaults = await SendAsync(server, HttpMethod.Post, "/v1/translate", """{"text":"hello"}""");
        Assert.Equal(HttpStatusCode.OK, defaults.Status);
        Assert.Equal("microsoft", defaults.Body.GetProperty("engine").GetString());
        Assert.Equal("微软翻译", defaults.Body.GetProperty("engineName").GetString());
        Assert.Equal("en", defaults.Body.GetProperty("target").GetString());
        Assert.Equal([(TranslateChoice.Microsoft, "hello", "auto")], calls);

        calls.Clear();
        var doubao = await SendAsync(server, HttpMethod.Post, "/v1/translate", """{"text":"多行\n文字","engine":" DOUBAO ","target":"ZH-hant"}""");
        Assert.Equal(HttpStatusCode.OK, doubao.Status);
        Assert.Equal("doubao", doubao.Body.GetProperty("engine").GetString());
        Assert.Equal("豆包翻译", doubao.Body.GetProperty("engineName").GetString());
        Assert.Equal("zh-Hant", doubao.Body.GetProperty("target").GetString());
        Assert.Equal([(TranslateChoice.Doubao, "多行\n文字", "zh-Hant")], calls);

        calls.Clear();
        var emptyEngine = await SendAsync(server, HttpMethod.Post, "/v1/translate", """{"text":"hi","engine":"","target":""}""");
        Assert.Equal(HttpStatusCode.OK, emptyEngine.Status);
        Assert.Equal([(TranslateChoice.Microsoft, "hi", "auto")], calls);
    }

    [Fact]
    public async Task Translate_MissingCredential_ReturnsEngineUnavailableWithoutCalling()
    {
        const string notice = "还没填讯飞机器翻译凭据";
        var calls = 0;
        using var server = StartServer(
            missing: choice => choice == TranslateChoice.Xfyun ? notice : "",
            translate: (_, _, _, _) =>
            {
                calls++;
                return Task.FromResult(new TranslateOutcome("x", "en"));
            });

        var res = await SendAsync(server, HttpMethod.Post, "/v1/translate", """{"text":"你好","engine":"xfyun"}""");
        Assert.Equal(HttpStatusCode.BadRequest, res.Status);
        var error = res.Body.GetProperty("error");
        Assert.Equal("engine_unavailable", error.GetProperty("code").GetString());
        Assert.Equal(notice, error.GetProperty("message").GetString());
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Translate_UpstreamFailure_Returns502WithProviderMessage()
    {
        using var server = StartServer(
            translate: (_, _, _, _) => throw new TranslateException("11200", "讯飞机器翻译没有可用授权或字符量（错误码 11200）"));

        var res = await SendAsync(server, HttpMethod.Post, "/v1/translate", """{"text":"你好","engine":"xfyun"}""");
        Assert.Equal(HttpStatusCode.BadGateway, res.Status);
        var error = res.Body.GetProperty("error");
        Assert.Equal("translate_failed", error.GetProperty("code").GetString());
        Assert.Equal("讯飞机器翻译没有可用授权或字符量（错误码 11200）", error.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Translate_InvalidRequests_Return400Or405()
    {
        var calls = 0;
        using var server = StartServer(translate: (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(new TranslateOutcome("x", "en"));
        });

        var cases = new (string? Json, string Code)[]
        {
            (null, "bad_request"),
            ("{oops", "bad_request"),
            ("[]", "bad_request"),
            ("{}", "invalid_text"),
            ("""{"text":"   "}""", "invalid_text"),
            ("""{"text":123}""", "invalid_text"),
            ("""{"text":"hi","target":"xx"}""", "invalid_target"),
            ("""{"text":"hi","target":5}""", "invalid_target"),
            ("""{"text":"hi","engine":"google"}""", "invalid_engine"),
            ("""{"text":"hi","engine":3}""", "invalid_engine"),
        };
        foreach (var (json, code) in cases)
        {
            var res = await SendAsync(server, HttpMethod.Post, "/v1/translate", json);
            Assert.Equal(HttpStatusCode.BadRequest, res.Status);
            Assert.Equal(code, res.Body.GetProperty("error").GetProperty("code").GetString());
            Assert.False(string.IsNullOrWhiteSpace(res.Body.GetProperty("error").GetProperty("message").GetString()));
        }

        var getTranslate = await SendAsync(server, HttpMethod.Get, "/v1/translate");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, getTranslate.Status);
        Assert.Equal("POST", getTranslate.Allow);
        Assert.Equal("method_not_allowed", getTranslate.Body.GetProperty("error").GetProperty("code").GetString());

        var postEngines = await SendAsync(server, HttpMethod.Post, "/v1/engines", "{}");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, postEngines.Status);
        Assert.Equal("GET", postEngines.Allow);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Compare_RunsEnginesInRequestedOrderAndIsolatesFailures()
    {
        var calls = new List<(TranslateChoice Choice, string Text, string Target)>();
        using var server = StartServer(
            missing: choice => choice == TranslateChoice.Doubao ? "缺豆包凭据" : "",
            translate: async (choice, text, target, _) =>
            {
                calls.Add((choice, text, target));
                await Task.Yield();
                return choice switch
                {
                    TranslateChoice.Bing => throw new InvalidOperationException("boom"),
                    TranslateChoice.Microsoft => throw new TranslateException("401", "微软挂了"),
                    _ => new TranslateOutcome($"{choice}:{text}", target == "auto" ? "en" : target),
                };
            });

        var all = await SendAsync(server, HttpMethod.Post, "/v1/translate/compare", """{"text":"你好"}""");
        Assert.Equal(HttpStatusCode.OK, all.Status);
        var results = all.Body.GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(["bing", "microsoft", "xfyun", "doubao"], results.Select(r => r.GetProperty("engine").GetString() ?? "").ToArray());
        Assert.Equal(
            ["必应网页翻译", "微软翻译", "讯飞机器翻译", "豆包翻译"],
            results.Select(r => r.GetProperty("engineName").GetString() ?? "").ToArray());
        Assert.Equal([false, false, true, false], results.Select(r => r.GetProperty("ok").GetBoolean()).ToArray());

        Assert.Equal("internal_error", results[0].GetProperty("error").GetProperty("code").GetString());
        Assert.False(results[0].TryGetProperty("translation", out _));
        Assert.Equal("translate_failed", results[1].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("微软挂了", results[1].GetProperty("error").GetProperty("message").GetString());
        Assert.Equal("Xfyun:你好", results[2].GetProperty("translation").GetString());
        Assert.Equal("en", results[2].GetProperty("target").GetString());
        Assert.False(results[2].TryGetProperty("error", out _));
        Assert.Equal("engine_unavailable", results[3].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("缺豆包凭据", results[3].GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(
            [TranslateChoice.Bing, TranslateChoice.Microsoft, TranslateChoice.Xfyun],
            calls.Select(c => c.Choice).ToArray());

        // 指定引擎子集：按请求顺序返回、重复的只留一个。
        calls.Clear();
        var subset = await SendAsync(server, HttpMethod.Post, "/v1/translate/compare", """{"text":"hi","target":"ja","engines":["xfyun","bing","xfyun"]}""");
        Assert.Equal(HttpStatusCode.OK, subset.Status);
        var subsetResults = subset.Body.GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(["xfyun", "bing"], subsetResults.Select(r => r.GetProperty("engine").GetString() ?? "").ToArray());
        Assert.Equal("ja", subsetResults[0].GetProperty("target").GetString());
        Assert.Equal(
            [(TranslateChoice.Xfyun, "hi", "ja"), (TranslateChoice.Bing, "hi", "ja")],
            calls);

        // 非法 engines。
        calls.Clear();
        foreach (var json in new[]
        {
            """{"text":"hi","engines":[]}""",
            """{"text":"hi","engines":["nope"]}""",
            """{"text":"hi","engines":["bing",1]}""",
            """{"text":"hi","engines":"bing"}""",
        })
        {
            var bad = await SendAsync(server, HttpMethod.Post, "/v1/translate/compare", json);
            Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
            Assert.Equal("invalid_engine", bad.Body.GetProperty("error").GetProperty("code").GetString());
        }

        Assert.Empty(calls);
    }

    [Fact]
    public async Task RawProtocol_RejectsOversizeChunkedMissingLengthAndMalformed()
    {
        using var server = StartServer();
        var oversized = await RawExchangeAsync(
            server.Port,
            "POST /v1/translate HTTP/1.1\r\nHost: 127.0.0.1\r\nX-BobIme-Token: test-token\r\nContent-Length: 3000000\r\n\r\n");
        var (overStatus, overBody) = SplitRaw(oversized);
        Assert.Equal(413, overStatus);
        Assert.Equal("payload_too_large", overBody.GetProperty("error").GetProperty("code").GetString());

        var chunked = await RawExchangeAsync(
            server.Port,
            "POST /v1/translate HTTP/1.1\r\nHost: 127.0.0.1\r\nX-BobIme-Token: test-token\r\nTransfer-Encoding: chunked\r\n\r\n0\r\n\r\n");
        var (chunkStatus, chunkBody) = SplitRaw(chunked);
        Assert.Equal(411, chunkStatus);
        Assert.Equal("length_required", chunkBody.GetProperty("error").GetProperty("code").GetString());

        var noLength = await RawExchangeAsync(
            server.Port,
            "POST /v1/translate HTTP/1.1\r\nHost: 127.0.0.1\r\nX-BobIme-Token: test-token\r\n\r\n");
        Assert.Equal(411, SplitRaw(noLength).Status);

        var malformed = await RawExchangeAsync(server.Port, "GARBAGE\r\n\r\n");
        var (badStatus, badBody) = SplitRaw(malformed);
        Assert.Equal(400, badStatus);
        Assert.Equal("bad_request", badBody.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Dispose_StopsListening()
    {
        var server = StartServer();
        var port = server.Port;
        var ok = await SendAsync(server, HttpMethod.Get, "/v1/ping", token: null);
        Assert.Equal(HttpStatusCode.OK, ok.Status);

        server.Dispose();
        await Assert.ThrowsAnyAsync<SocketException>(async () =>
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port);
        });
    }

    [Fact]
    public void Token_LoadOrCreate_GeneratesHexAndKeepsExisting()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bobime-api-test-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "translate-api-token.txt");
        try
        {
            var first = TranslateApiToken.LoadOrCreate(path);
            Assert.Equal(48, first.Length);
            Assert.Matches("^[0-9a-f]{48}$", first);
            Assert.Equal(first, File.ReadAllText(path));

            Assert.Equal(first, TranslateApiToken.LoadOrCreate(path));

            File.WriteAllText(path, "  abc123  \n");
            Assert.Equal("abc123", TranslateApiToken.LoadOrCreate(path));

            File.Delete(path);
            var again = TranslateApiToken.LoadOrCreate(path);
            Assert.NotEqual(first, again);
            Assert.Equal(48, again.Length);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Host_Configure_StartsStopsAndReportsFailure()
    {
        var loads = 0;
        using var host = new TranslateApiHost(
            () => TranslateChoice.Bing,
            _ => "",
            (_, text, _, _) => Task.FromResult(new TranslateOutcome("译:" + text, "en")),
            () =>
            {
                loads++;
                return "host-token";
            });

        var first = FreePort();
        var second = FreePort();
        host.Configure(false, first);
        Assert.Equal(0, host.ActivePort);
        Assert.Null(host.Notice);
        Assert.Equal(0, loads);

        host.Configure(true, first);
        Assert.Equal(first, host.ActivePort);
        Assert.Null(host.Notice);
        Assert.Equal(1, loads);
        var ping = await SendToPortAsync(first, HttpMethod.Get, "/v1/ping", token: null);
        Assert.Equal(HttpStatusCode.OK, ping.Status);
        var translate = await SendToPortAsync(first, HttpMethod.Post, "/v1/translate", """{"text":"你好"}""", token: "host-token");
        Assert.Equal("译:你好", translate.Body.GetProperty("translation").GetString());

        // 开关、端口都没变：不重启，也不重新读令牌。
        host.Configure(true, first);
        Assert.Equal(first, host.ActivePort);
        Assert.Equal(1, loads);

        // 换端口：旧端口停掉，新端口接上。
        host.Configure(true, second);
        Assert.Equal(second, host.ActivePort);
        Assert.Equal(2, loads);
        await Assert.ThrowsAnyAsync<SocketException>(async () =>
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, first);
        });
        Assert.Equal(HttpStatusCode.OK, (await SendToPortAsync(second, HttpMethod.Get, "/v1/ping", token: null)).Status);

        // 端口被占：不抛异常，Notice 说明原因；换一个空闲端口能恢复。
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        var busy = ((IPEndPoint)blocker.LocalEndpoint).Port;
        try
        {
            host.Configure(true, busy);
            Assert.Equal(0, host.ActivePort);
            Assert.NotNull(host.Notice);
            Assert.Contains(busy.ToString(), host.Notice);
            Assert.Contains("没能启动", host.Notice);
        }
        finally
        {
            blocker.Stop();
        }

        host.Configure(true, first);
        Assert.Equal(first, host.ActivePort);
        Assert.Null(host.Notice);

        // 关掉接口：停止监听。
        host.Configure(false, first);
        Assert.Equal(0, host.ActivePort);
        Assert.Null(host.Notice);

        host.Dispose();
        host.Configure(true, first);
        Assert.Equal(0, host.ActivePort);
    }

    [Fact]
    public void Host_TokenFailure_ReportsNoticeThenRecovers()
    {
        var fail = true;
        using var host = new TranslateApiHost(
            () => TranslateChoice.Bing,
            _ => "",
            (_, text, _, _) => Task.FromResult(new TranslateOutcome("译:" + text, "en")),
            () =>
            {
                if (fail)
                {
                    throw new IOException("令牌文件写不进去");
                }

                return "host-token";
            });

        var port = FreePort();
        host.Configure(true, port);
        Assert.Equal(0, host.ActivePort);
        Assert.NotNull(host.Notice);
        Assert.Contains("令牌文件写不进去", host.Notice);

        fail = false;
        host.Configure(true, port);
        Assert.Equal(port, host.ActivePort);
        Assert.Null(host.Notice);
    }

    [Fact]
    public async Task Manager_ExposesDefaultChoicePerChoiceNoticeAndApiEntry()
    {
        using var hook = new LowLevelKeyboardHook { OnKeyDown = _ => false };
        using var manager = new TranslationManager(_ => { }, hook, _ => { });
        manager.Configure(
            new AppSettings { TranslateEngine = TranslateEngine.LocalOcr, TranslateTextProvider = TranslateTextProvider.Bing },
            "");
        Assert.Equal(TranslateChoice.Bing, manager.DefaultChoice);
        Assert.Equal("", manager.MissingCredentialNoticeFor(TranslateChoice.Bing));
        Assert.Equal(MicrosoftTranslateClient.KeyNotice, manager.MissingCredentialNoticeFor(TranslateChoice.Microsoft));
        Assert.Equal(XfyunTranslateClient.MissingCredentialNotice, manager.MissingCredentialNoticeFor(TranslateChoice.Xfyun));
        Assert.Equal(TranslationManager.MissingKeyNotice, manager.MissingCredentialNoticeFor(TranslateChoice.Doubao));

        manager.Configure(new AppSettings(), "doubao-key");
        Assert.Equal(TranslateChoice.Doubao, manager.DefaultChoice);
        Assert.Equal("", manager.MissingCredentialNoticeFor(TranslateChoice.Doubao));

        manager.Configure(new AppSettings(), "");
        var ex = await Assert.ThrowsAsync<TranslateException>(() =>
            manager.TranslateForApiAsync(TranslateChoice.Doubao, "你好", "en", CancellationToken.None));
        Assert.Equal(TranslationManager.MissingKeyNotice, ex.Message);
    }

    [Fact]
    public void Settings_ApiFields_DefaultsCloneRoundTripAndNormalize()
    {
        var defaults = new AppSettings();
        Assert.True(defaults.TranslateApiEnabled);
        Assert.Equal(AppSettings.DefaultTranslateApiPort, defaults.TranslateApiPort);

        var live = new AppSettings { TranslateApiEnabled = false, TranslateApiPort = 18080 };
        var draft = live.Clone();
        Assert.False(draft.TranslateApiEnabled);
        Assert.Equal(18080, draft.TranslateApiPort);
        draft.TranslateApiPort = 18081;
        Assert.Equal(18080, live.TranslateApiPort);

        var dir = Path.Combine(Path.GetTempPath(), "bobime-settings-test-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "settings.json");
        try
        {
            live.Save(path);
            var json = File.ReadAllText(path);
            Assert.Contains("\"translateApiEnabled\": false", json);
            Assert.Contains("\"translateApiPort\": 18080", json);
            var loaded = AppSettings.Load(path);
            Assert.False(loaded.TranslateApiEnabled);
            Assert.Equal(18080, loaded.TranslateApiPort);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        Assert.Equal(17628, new AppSettings { TranslateApiPort = 80 }.Normalized().TranslateApiPort);
        Assert.Equal(17628, new AppSettings { TranslateApiPort = 0 }.Normalized().TranslateApiPort);
        Assert.Equal(17628, new AppSettings { TranslateApiPort = 65536 }.Normalized().TranslateApiPort);
        Assert.Equal(1024, new AppSettings { TranslateApiPort = 1024 }.Normalized().TranslateApiPort);
        Assert.Equal(65535, new AppSettings { TranslateApiPort = 65535 }.Normalized().TranslateApiPort);
        Assert.Equal(19000, new AppSettings { TranslateApiPort = 19000 }.Normalized().TranslateApiPort);
    }

    [Fact]
    public void SettingsForm_ApiControls_LoadReadDraftAndFollowTranslateGate()
    {
        RunSta(() =>
        {
            using var form = new SettingsForm(
                new AppSettings { TranslateEnabled = true, TranslateApiEnabled = false, TranslateApiPort = 19000 },
                false, null, (_, _) => [], "", "");
            var apiEnabled = (CheckBox)FormField(form, "_translateApiEnabled");
            var apiPort = (NumericUpDown)FormField(form, "_translateApiPort");
            var translateEnabled = (CheckBox)FormField(form, "_translateEnabled");

            Assert.False(apiEnabled.Checked);
            Assert.Equal(19000, (int)apiPort.Value);
            Assert.True(apiEnabled.Enabled);
            Assert.False(apiPort.Enabled);

            apiEnabled.Checked = true;
            Assert.True(apiPort.Enabled);
            apiPort.Value = 18500;
            var draft = (AppSettings)Invoke(form, "ReadDraft");
            Assert.True(draft.TranslateApiEnabled);
            Assert.Equal(18500, draft.TranslateApiPort);

            // 关掉「启用翻译」：本机接口的开关和端口一起灰掉。
            translateEnabled.Checked = false;
            Assert.False(apiEnabled.Enabled);
            Assert.False(apiPort.Enabled);
            translateEnabled.Checked = true;
            Assert.True(apiEnabled.Enabled);
            Assert.True(apiPort.Enabled);
        });
    }

    [Fact]
    public void HelpDocument_EmbedsApiGuide_AndFillHelpRendersCodeFence()
    {
        var doc = InfoPages.HelpDocument();
        Assert.Contains("翻译引擎凭据申请教程", doc);
        Assert.Contains("本机翻译接口（给 BkCAD 等本机软件调用）", doc);
        Assert.Contains("POST /v1/translate/compare", doc);
        Assert.Contains("X-BobIme-Token", doc);
        Assert.Contains("translate-api-token.txt", doc);

        RunSta(() =>
        {
            using var body = new Font("Microsoft YaHei UI", 9.75f);
            using var bold = new Font("Microsoft YaHei UI", 9.75f, FontStyle.Bold);
            using var box = InfoPages.NewBox(body);
            box.Size = new Size(900, 600);
            const string markdown = "说明文字\n\n```csharp\nvar x = 1;\n    indented();\n```\n\n后文\n";

            InfoPages.FillHelp(box, markdown, body, bold);

            var text = box.Text;
            Assert.DoesNotContain("```", text);
            Assert.Contains("说明文字", text);
            Assert.Contains("var x = 1;", text);
            Assert.Contains("    indented();", text);
            Assert.Contains("后文", text);
            var codeIndex = text.IndexOf("var x = 1;", StringComparison.Ordinal);
            box.Select(codeIndex, 1);
            Assert.Equal("Consolas", box.SelectionFont?.Name);
        });
    }

    private static TranslateApiServer StartServer(
        Func<TranslateChoice>? defaultChoice = null,
        Func<TranslateChoice, string>? missing = null,
        Func<TranslateChoice, string, string, CancellationToken, Task<TranslateOutcome>>? translate = null,
        string token = "test-token")
    {
        var server = new TranslateApiServer(
            0,
            token,
            defaultChoice ?? (() => TranslateChoice.Xfyun),
            missing ?? (_ => ""),
            translate ?? ((_, text, target, _) => Task.FromResult(new TranslateOutcome("译:" + text, target == "auto" ? "en" : target))));
        server.Start();
        return server;
    }

    private static Task<(HttpStatusCode Status, JsonElement Body, string ContentType, string? Allow)> SendAsync(
        TranslateApiServer server,
        HttpMethod method,
        string path,
        string? json = null,
        string? token = "test-token",
        bool bearer = false) =>
        SendToPortAsync(server.Port, method, path, json, token, bearer);

    private static async Task<(HttpStatusCode Status, JsonElement Body, string ContentType, string? Allow)> SendToPortAsync(
        int port,
        HttpMethod method,
        string path,
        string? json = null,
        string? token = "test-token",
        bool bearer = false)
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}"),
        };
        using var request = new HttpRequestMessage(method, path);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        if (token is not null)
        {
            if (bearer)
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            }
            else
            {
                request.Headers.TryAddWithoutValidation("X-BobIme-Token", token);
            }
        }

        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        string? allow = null;
        if (response.Headers.TryGetValues("Allow", out var values) || response.Content.Headers.TryGetValues("Allow", out values))
        {
            allow = string.Join(",", values);
        }

        return (response.StatusCode, doc.RootElement.Clone(), response.Content.Headers.ContentType?.MediaType ?? "", allow);
    }

    private static async Task<string> RawExchangeAsync(int port, string request)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
        await stream.FlushAsync();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private static (int Status, JsonElement Body) SplitRaw(string response)
    {
        var split = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        Assert.True(split > 0, "响应缺少头部分隔");
        var head = response[..split];
        var firstLine = head.Split("\r\n")[0].Split(' ');
        var status = int.Parse(firstLine[1]);
        var body = response[(split + 4)..];
        using var doc = JsonDocument.Parse(body);
        return (status, doc.RootElement.Clone());
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static object FormField(SettingsForm form, string name) =>
        typeof(SettingsForm).GetField(name, Private)!.GetValue(form)!;

    private static object Invoke(SettingsForm form, string method) =>
        typeof(SettingsForm).GetMethod(method, Private)!.Invoke(form, null)!;

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            ExceptionDispatchInfo.Capture(error).Throw();
        }
    }
}
