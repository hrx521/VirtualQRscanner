using System.Text.Json;
using System.Text.Json.Serialization;

namespace VScan.Protocol;

/// <summary>UDP 发现请求：手机广播 "vscan.who"，PC 单播回复。</summary>
public sealed record DiscoveryWho
{
    public string T { get; init; } = DiscoveryProtocol.WhoType;
    public int V { get; init; } = ProtocolVersion.Current;
}

/// <summary>UDP 发现响应。</summary>
public sealed record DiscoveryInfo
{
    public string T { get; init; } = DiscoveryProtocol.InfoType;
    public int V { get; init; } = ProtocolVersion.Current;
    public required string PcId { get; init; }
    public required string Name { get; init; }
    public int Port { get; init; }
    public string? Fp { get; init; }
    public bool Pairing { get; init; }
}

/// <summary>发现协议的编解码与常量。</summary>
public static class DiscoveryProtocol
{
    public const string WhoType = "vscan.who";
    public const string InfoType = "vscan.disc";
    public const int Port = 47101;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static byte[] EncodeWho() => JsonSerializer.SerializeToUtf8Bytes(new DiscoveryWho(), Json);

    public static byte[] EncodeInfo(DiscoveryInfo info) => JsonSerializer.SerializeToUtf8Bytes(info, Json);

    public static DiscoveryWho? ParseWho(ReadOnlySpan<byte> payload)
        => TryParse<DiscoveryWho>(payload);

    public static DiscoveryInfo? ParseInfo(ReadOnlySpan<byte> payload)
        => TryParse<DiscoveryInfo>(payload);

    private static T? TryParse<T>(ReadOnlySpan<byte> payload)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(payload, Json);
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
