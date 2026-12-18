using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace BobIme.Shell.Speech;

/// <summary>服务端分句里的一句；<see cref="Definite"/> 为真表示这句已定稿，后面不会再改。</summary>
public sealed record AsrUtterance(bool Definite, string Text);

/// <summary>一帧识别响应解出来的东西：当前全文、分句列表、是不是最后一包。</summary>
public sealed record AsrUpdate(string Text, IReadOnlyList<AsrUtterance> Utterances, bool IsLast);

/// <summary>豆包语音报回来的错，或者连不上时翻好的中文说法；<see cref="Code"/> 是服务端错误码，连接类错误为 0。</summary>
public sealed class AsrException : Exception
{
    public AsrException(int code, string message)
        : base(message) => Code = code;

    public int Code { get; }
}

/// <summary>
/// 豆包流式语音识别的二进制分帧。协议是：4 字节头 + 可选 4 字节序号 + 4 字节负载长度 + 负载，
/// 序号和长度都是大端。客户端上行一律 gzip，下行按帧头里的压缩位解。
/// </summary>
public static class AsrProtocol
{
    private const byte VersionAndHeaderSize = 0x11; // protocol 0b0001 | header 4 字节 (1 × 4)

    private const byte FullClientRequest = 0b0001;
    private const byte AudioOnlyRequest = 0b0010;
    private const byte ErrorResponse = 0b1111;

    private const byte FlagPositiveSequence = 0b0001;
    private const byte FlagLast = 0b0010;
    private const byte FlagLastSequence = 0b0011;

    private const byte SerializationJson = 0b0001;
    private const byte CompressionGzip = 0b0001;

    /// <summary>建会话后的第一条：JSON 写法的完整客户端请求，带正数序号。</summary>
    public static byte[] BuildFullClientRequest(string json, int sequence)
    {
        var payload = Gzip(Encoding.UTF8.GetBytes(json));
        return BuildFrame(FullClientRequest, FlagPositiveSequence, SerializationJson, CompressionGzip, sequence, payload);
    }

    /// <summary>一段音频；<paramref name="last"/> 为真时是最后一段，序号写负数做结束标记。</summary>
    public static byte[] BuildAudioPacket(ReadOnlySpan<byte> pcm, int sequence, bool last) =>
        BuildFrame(
            AudioOnlyRequest,
            last ? FlagLastSequence : FlagPositiveSequence,
            serialization: 0,
            CompressionGzip,
            last ? -sequence : sequence,
            Gzip(pcm));

    /// <summary>识别请求的 JSON：音频固定 16 kHz / 16 bit / 单声道 PCM，<paramref name="smooth"/> 对应语义顺滑。</summary>
    public static string BuildRequestJson(bool live, bool smooth)
    {
        var request = new Dictionary<string, object?>
        {
            ["model_name"] = "bigmodel",
            ["enable_itn"] = true,
            ["enable_punc"] = true,
            ["enable_ddc"] = smooth,
            ["show_utterances"] = true,
        };
        if (live)
        {
            // 二遍识别：每句先用流式结果顶上，判停后再用非流式重认一遍才定稿，definite 之后更准。
            request["enable_nonstream"] = true;
            request["result_type"] = "full";
        }

        var body = new Dictionary<string, object?>
        {
            ["user"] = new Dictionary<string, object?> { ["uid"] = "bobime" },
            ["audio"] = new Dictionary<string, object?>
            {
                ["format"] = "pcm",
                ["codec"] = "raw",
                ["rate"] = 16000,
                ["bits"] = 16,
                ["channel"] = 1,
            },
            ["request"] = request,
        };
        return JsonSerializer.Serialize(body);
    }

    /// <summary>把服务端下行的一帧解成识别结果；错误帧和带错误码的响应一律抛 <see cref="AsrException"/>。</summary>
    public static AsrUpdate Parse(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4)
        {
            throw new AsrException(0, "豆包语音返回了看不懂的响应");
        }

        var headerSize = (frame[0] & 0x0F) * 4;
        if (headerSize < 4 || headerSize > frame.Length)
        {
            throw new AsrException(0, "豆包语音返回了看不懂的响应");
        }

        var messageType = (byte)(frame[1] >> 4);
        var flags = (byte)(frame[1] & 0x0F);
        var compression = (byte)(frame[2] & 0x0F);
        var offset = headerSize;

        if (messageType == ErrorResponse)
        {
            var code = ReadInt32(frame, ref offset);
            var size = ReadLength(frame, ref offset);
            var detail = DecodeText(ExtractPayload(frame, offset, size));
            throw new AsrException(code, AsrErrors.Describe(code, detail));
        }

        // 0b0001 / 0b0011 带 4 字节序号（最后一包写负数）；0b0000 / 0b0010 不带。
        if ((flags & FlagPositiveSequence) != 0)
        {
            ReadInt32(frame, ref offset);
        }

        // 是不是最后一包看帧头 flags 的 0b0010 位：负载 JSON 里没有这个标志。
        var isLast = (flags & FlagLast) != 0;

        var payloadSize = ReadLength(frame, ref offset);
        var payload = ExtractPayload(frame, offset, payloadSize);
        if (compression == CompressionGzip)
        {
            payload = Gunzip(payload);
        }

        return ParsePayload(payload, isLast);
    }

    private static byte[] BuildFrame(byte messageType, byte flags, byte serialization, byte compression, int sequence, byte[] payload)
    {
        var frame = new byte[4 + 4 + 4 + payload.Length];
        frame[0] = VersionAndHeaderSize;
        frame[1] = (byte)((messageType << 4) | flags);
        frame[2] = (byte)((serialization << 4) | compression);
        frame[3] = 0;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4), sequence);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(8), payload.Length);
        payload.CopyTo(frame, 12);
        return frame;
    }

    private static AsrUpdate ParsePayload(byte[] payload, bool isLast)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new AsrUpdate("", [], isLast);
            }

            var code = ReadInt(root, "code", 0);
            if (code != 0)
            {
                var detail = ReadString(root, "message") ?? "";
                throw new AsrException(code, AsrErrors.Describe(code, detail));
            }

            // 负载 JSON 的根就是 {"audio_info":…, "result":…}，result 可能是对象或数组。
            var text = new StringBuilder();
            var utterances = new List<AsrUtterance>();
            if (root.TryGetProperty("result", out var result))
            {
                if (result.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in result.EnumerateArray())
                    {
                        ReadResultItem(item, text, utterances);
                    }
                }
                else if (result.ValueKind == JsonValueKind.Object)
                {
                    ReadResultItem(result, text, utterances);
                }
            }

            return new AsrUpdate(text.ToString(), utterances, isLast);
        }
        catch (JsonException)
        {
            throw new AsrException(0, "豆包语音返回了看不懂的响应");
        }
    }

    private static void ReadResultItem(JsonElement item, StringBuilder text, List<AsrUtterance> utterances)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var itemText = ReadString(item, "text") ?? "";
        if (itemText.Length > 0)
        {
            text.Append(itemText);
        }
        else if (item.TryGetProperty("utterances", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var utterance in list.EnumerateArray())
            {
                if (utterance.ValueKind == JsonValueKind.Object)
                {
                    text.Append(ReadString(utterance, "text") ?? "");
                }
            }
        }

        if (!item.TryGetProperty("utterances", out var utterancesElement) || utterancesElement.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var utterance in utterancesElement.EnumerateArray())
        {
            if (utterance.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            utterances.Add(new AsrUtterance(ReadBool(utterance, "definite"), ReadString(utterance, "text") ?? ""));
        }
    }

    private static int ReadInt32(ReadOnlySpan<byte> frame, ref int offset)
    {
        if (offset + 4 > frame.Length)
        {
            throw new AsrException(0, "豆包语音返回了看不懂的响应");
        }

        var value = BinaryPrimitives.ReadInt32BigEndian(frame[offset..]);
        offset += 4;
        return value;
    }

    private static int ReadLength(ReadOnlySpan<byte> frame, ref int offset)
    {
        var value = ReadInt32(frame, ref offset);
        if (value < 0)
        {
            throw new AsrException(0, "豆包语音返回了看不懂的响应");
        }

        return value;
    }

    private static byte[] ExtractPayload(ReadOnlySpan<byte> frame, int offset, int size)
    {
        if (offset + size > frame.Length)
        {
            throw new AsrException(0, "豆包语音返回了看不懂的响应");
        }

        return frame.Slice(offset, size).ToArray();
    }

    private static string DecodeText(byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                return ReadString(doc.RootElement, "error") ?? ReadString(doc.RootElement, "message") ?? "";
            }

            return doc.RootElement.ValueKind == JsonValueKind.String ? doc.RootElement.GetString() ?? "" : "";
        }
        catch (JsonException)
        {
            return Encoding.UTF8.GetString(data).Trim();
        }
    }

    private static string? ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool ReadBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static int ReadInt(JsonElement obj, string name, int fallback)
    {
        if (!obj.TryGetProperty(name, out var value))
        {
            return fallback;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), out var parsed) => parsed,
            _ => fallback,
        };
    }

    private static byte[] Gzip(ReadOnlySpan<byte> data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }

    private static byte[] Gunzip(byte[] data)
    {
        try
        {
            using var input = new MemoryStream(data);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            throw new AsrException(0, "豆包语音返回了看不懂的响应");
        }
    }
}

/// <summary>把服务端错误码和连接失败翻成用户看得懂的一句话。</summary>
public static class AsrErrors
{
    public static string Describe(int code, string? detail = null)
    {
        var hint = code switch
        {
            45000001 => "豆包语音说请求参数不对，请检查 API Key 和资源 ID 是否对得上",
            45000002 => "没有录到声音",
            45000081 => "等声音等超时了",
            45000151 => "音频格式不对",
            55000031 => "豆包语音服务正忙，请稍后再试",
            >= 55000000 and < 56000000 => "豆包语音服务内部出错，请稍后再试",
            _ => "豆包语音识别失败",
        };
        detail = detail?.Trim();
        return detail is { Length: > 0 and <= 120 } ? $"{hint}（{detail}）" : hint;
    }

    public static string DescribeConnectStatus(int statusCode) => statusCode switch
    {
        401 or 403 => "豆包语音拒绝了 API Key：Key 不对，或者这个 Key 没开通语音识别服务",
        404 => "豆包语音找不到这个资源：请检查资源 ID 是否开通",
        429 => "豆包语音请求太频繁，或者并发额度用完了，请稍后再试",
        > 0 => $"连接豆包语音失败（HTTP {statusCode}）",
        _ => "连不上豆包语音服务，请检查网络",
    };
}
