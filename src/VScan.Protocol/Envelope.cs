using System.Text.Json;
using System.Text.Json.Serialization;

namespace VScan.Protocol;

/// <summary>协议常量。</summary>
public static class ProtocolVersion
{
    public const int Current = 1;
    public const string WebSocketSubProtocol = "vscan.v1";
    public const string DiscoveryService = "vscan.disc";
}

/// <summary>消息类型常量。</summary>
public static class MessageTypes
{
    public const string Hello = "hello";
    public const string HelloOk = "hello_ok";
    public const string PairRequest = "pair_req";
    public const string PairOk = "pair_ok";
    public const string PairReject = "pair_reject";
    public const string Scan = "scan";
    public const string ScanAck = "scan_ack";
    public const string Control = "control";
    public const string Ping = "ping";
    public const string Pong = "pong";
    public const string Error = "error";
    public const string Bye = "bye";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Hello, HelloOk, PairRequest, PairOk, PairReject,
        Scan, ScanAck, Control, Ping, Pong, Error, Bye,
    };
}

/// <summary>
/// 统一信封。所有 WS 消息都是它的 JSON 序列化。
/// </summary>
public sealed record Envelope
{
    /// <summary>协议主版本。</summary>
    public int V { get; init; } = ProtocolVersion.Current;

    public required string Type { get; init; }

    /// <summary>消息 ID（GUID v7），幂等键。</summary>
    public required string Id { get; init; }

    /// <summary>Unix 毫秒。</summary>
    public long Ts { get; init; }

    /// <summary>会话内单调递增序号；scan 强依赖。</summary>
    public long Seq { get; init; }

    public required string From { get; init; }

    public string? To { get; init; }

    public JsonElement? Body { get; init; }

    public static Envelope Create<TBody>(
        string type,
        TBody body,
        string from,
        long seq = 0,
        string? to = null)
        => new()
        {
            Type = type,
            Id = MessageId.New(),
            Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Seq = seq,
            From = from,
            To = to,
            Body = JsonSerializer.SerializeToElement(body, ProtocolCodec.Options),
        };
}

/// <summary>消息 ID 生成器：GUID v7（时间有序，便于排序与排障）。</summary>
public static class MessageId
{
    public static string New() => Guid.CreateVersion7().ToString("N");
}

/// <summary>JSON 编解码。</summary>
public static class ProtocolCodec
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static string Serialize(Envelope envelope)
        => JsonSerializer.Serialize(envelope, Options);

    public static bool TryParse(string json, out Envelope? envelope, out string? error)
    {
        envelope = null;
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "empty";
            return false;
        }

        try
        {
            envelope = JsonSerializer.Deserialize<Envelope>(json, Options);
            if (envelope is null)
            {
                error = "null-envelope";
                return false;
            }

            return true;
        }
        catch (JsonException exception)
        {
            error = exception.Message;
            return false;
        }
    }

    public static TBody? ReadBody<TBody>(Envelope envelope)
    {
        if (envelope.Body is not { } body || body.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return default;
        }

        try
        {
            return body.Deserialize<TBody>(Options);
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
