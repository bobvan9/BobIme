# 本机翻译接口（给 BkCAD 等本机软件调用）

Bob 五笔在本机 127.0.0.1 上开放一个 HTTP JSON 接口，同一台电脑上的其他软件（如 BkCAD）可以调用它直接使用 Bob 五笔的翻译功能（必应网页翻译、微软翻译、讯飞机器翻译、豆包四种引擎，或指定的某一种）。接口只监听本机回环地址，不监听外网，不需要管理员权限，也不会弹窗。

## 开启与令牌

1. 托盘右键 → 设置… →「翻译」页，勾上「启用翻译」（本机接口跟着翻译总开关走，总开关没勾时接口不监听）。
2. 勾上「开放本机翻译接口」（默认已勾上），端口默认 17628，可在 1024–65535 之间修改。
3. 点「保存」，接口立即按新开关和端口监听或停止，不用重启程序。端口被别的程序占用时保存后会弹出提示，换一个端口即可。
4. 首次开启后，Bob 五笔会生成访问令牌文件：

   %APPDATA%\BobIme\translate-api-token.txt

   一般是 C:\Users\你的用户名\AppData\Roaming\BobIme\translate-api-token.txt。调用方读这个文件，把内容去掉首尾空白后放进请求头 X-BobIme-Token。

令牌只是防止本机其他程序误调，不是网络边界；不要把端口映射到外网。删掉令牌文件再重新开启（或在设置里开关一次并保存）会生成新令牌。

## 基本约定

- 地址：http://127.0.0.1:<端口>/v1/...
- 请求体和响应体都是 UTF-8 的 JSON（Content-Type: application/json）。
- 除 GET /v1/ping 外，每个请求都要带请求头 X-BobIme-Token: <令牌>；也接受 Authorization: Bearer <令牌>。
- 每个请求必须带 Content-Length 请求头（不支持 Transfer-Encoding: chunked 分块传输），请求体上限 2 MB。
- 每个连接只处理一个请求，响应后关闭（Connection: close）。
- 出错时统一返回 {"error":{"code":"...","message":"..."}}；message 是可以直接给用户看的中文，code 是给程序判断的字符串。
- 翻译日志只记引擎、语言、字数、耗时和结果码，不记要翻译的文字内容。

## GET /v1/ping：检查接口是否在运行

不需要令牌。响应 200：

{"ok":true,"app":"BobIme","version":"1.1.30","api":1}

## GET /v1/engines：列出默认引擎、各引擎是否可用和可选语言

需要令牌。响应 200：

{
  "default": "bing",
  "engines": [
    {"id":"bing","name":"必应网页翻译（免 Key）","available":true},
    {"id":"microsoft","name":"微软翻译（Azure）","available":true},
    {"id":"xfyun","name":"讯飞机器翻译（新）","available":true},
    {"id":"doubao","name":"豆包翻译","available":false,"reason":"还没填豆包翻译（火山方舟）的 API Key：托盘右键 → 设置… →「翻译」页填写"}
  ],
  "targets": [
    {"code":"auto","name":"自动（中文→英文，其他→中文）"},
    {"code":"zh","name":"中文（简体）"},
    {"code":"en","name":"英语"},
    ...
    {"code":"zh-Hant","name":"中文（繁体）"}
  ]
}

- default 是 Bob 五笔设置里当前选中的引擎，POST /v1/translate 不写 engine 时用它。
- 引擎 id 固定为 bing、microsoft、xfyun、doubao。
- available=false 表示该引擎缺凭据，reason 说明缺什么；调用这个引擎会返回 400 engine_unavailable。
- targets 是 target 可用的全部取值：auto 加 32 种语言代码（与设置里「翻译语言」一致）。

## POST /v1/translate：用一个引擎翻译一段文字

需要令牌。请求体示例：

{"text":"你好，世界","target":"auto","engine":"xfyun"}

- text：必填，非空字符串；原样交给翻译服务，可以含换行。全是空白的 text 返回 400 invalid_text。
- target：可省略、null 或空串，默认 auto；取值 auto 或 GET /v1/engines 里的 targets code（不区分大小写）。auto 时中文译成英文、其他语言译成中文。不认识的语言返回 400 invalid_target。
- engine：可省略、null 或空串，默认用设置里选中的引擎；取值 bing / microsoft / xfyun / doubao（不区分大小写）。不认识的引擎返回 400 invalid_engine。

成功响应 200：

{"translation":"Hello, world","target":"en","engine":"xfyun","engineName":"讯飞机器翻译"}

target 是实际译成的语言代码（auto 已按原文判断成具体语言）。engineName 是引擎的中文名。

失败响应：

- 400：invalid_text / invalid_target / invalid_engine / engine_unavailable（message 是缺凭据的说明）/ bad_request（JSON 不合法或不是对象）。
- 401：unauthorized（缺令牌或令牌不对）。
- 405：method_not_allowed（方法不对，看 Allow 响应头）。
- 502：translate_failed（上游翻译服务失败，message 是失败原因，如没领免费包、凭据失效、网络不通、必应要求人机验证）。

## POST /v1/translate/compare：同时用多个引擎翻译对照

需要令牌。请求体示例：

{"text":"你好，世界","target":"auto","engines":["bing","microsoft","xfyun","doubao"]}

- text、target 同上。
- engines：可省略或 null（四种引擎都译），或给非空数组（按给的顺序返回，重复的只留一个，最多四种）。给空数组或别的类型返回 400 invalid_engine。

成功响应 200，某个引擎失败不影响其他引擎：

{
  "results": [
    {"engine":"bing","engineName":"必应网页翻译","ok":true,"translation":"Hello, world","target":"en"},
    {"engine":"microsoft","engineName":"微软翻译","ok":false,"error":{"code":"engine_unavailable","message":"还没填微软翻译（Azure）凭据：托盘右键 → 设置… →「翻译」页填写"}}
  ]
}

成功项没有 error，失败项没有 translation 和 target；error.code 为 engine_unavailable（缺凭据）、translate_failed（上游失败）或 internal_error（内部错误）。整个请求本身不合法（JSON 坏了、text 空、target/engines 不认识、没令牌）仍按上面的错误信封返回 4xx。

## 状态码与错误码一览

- 200：成功。
- 400：bad_request、invalid_text、invalid_target、invalid_engine、engine_unavailable。
- 401：unauthorized。
- 404：not_found（路径不对）。
- 405：method_not_allowed。
- 411：length_required（缺 Content-Length，或用了分块传输）。
- 413：payload_too_large（请求体超过 2 MB）。
- 500：internal_error。
- 502：translate_failed。

## 在 BkCAD（C# / .NET）里调用

下面的示例用 .NET 自带的 HttpClient 和 System.Text.Json，不依赖第三方包：

```csharp
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

static string ReadToken()
{
    var path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "BobIme", "translate-api-token.txt");
    return File.ReadAllText(path).Trim();
}

// 翻译一段文字：engine 传 null 用 Bob 五笔设置里选的引擎，target 传 "auto" 或语言代码
static async Task<string> TranslateAsync(string text, string target = "auto", string? engine = null, CancellationToken ct = default)
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    using var request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:17628/v1/translate")
    {
        Content = JsonContent.Create(new { text, target, engine }),
    };
    request.Headers.TryAddWithoutValidation("X-BobIme-Token", ReadToken());

    using var response = await http.SendAsync(request, ct);
    var body = await response.Content.ReadAsStringAsync(ct);
    using var doc = JsonDocument.Parse(body);
    if (!response.IsSuccessStatusCode)
    {
        var message = doc.RootElement.TryGetProperty("error", out var error)
            && error.TryGetProperty("message", out var m) ? m.GetString() : null;
        throw new InvalidOperationException(message ?? $"Bob 五笔翻译接口返回 HTTP {(int)response.StatusCode}");
    }

    return doc.RootElement.GetProperty("translation").GetString() ?? "";
}
```

在 BkCAD 里接入时：

- 先用 GET http://127.0.0.1:17628/v1/ping 看接口是否在运行；连不上就提示「请先启动 Bob 五笔，并在 设置 → 翻译 里勾上『启用翻译』和『开放本机翻译接口』」。
- 用 GET /v1/engines 看当前默认引擎、各引擎 available 是否可用、可选语言列表；不要写死哪些引擎已经配好凭据。
- 端口可在 Bob 五笔设置里修改，改了要在 BkCAD 里同步改端口（或者在 BkCAD 里做成可配置的地址）。
- 每次调用现读令牌文件，不要复制到 BkCAD 自己的配置或安装包里：Bob 五笔重新生成令牌后旧令牌就失效了。
- 接口只在 Bob 五笔进程运行时可用；Bob 五笔退出后连接会被拒绝。
