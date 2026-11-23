namespace VScan.Core.Models;

/// <summary>一次完整扫码结果：解码 + GS1 解析 + UDI 结构化。</summary>
public sealed record ScanResult
{
    /// <summary>全局唯一扫码 ID（ULID/GUID），用于幂等与回执关联。</summary>
    public required string ScanId { get; init; }

    /// <summary>会话内单调递增序号，用于断线补发。</summary>
    public long Seq { get; init; }

    public required ScanCode Code { get; init; }

    public required Gs1ParseResult Gs1 { get; init; }

    public required UdiRecord Udi { get; init; }

    public required string DeviceId { get; init; }

    public DateTimeOffset ScannedAt { get; init; }

    /// <summary>原始字节的十六进制表示（空格分隔），供审计与问题复盘。</summary>
    public string RawHex => Convert.ToHexString(Code.GetPayloadBytes());

    /// <summary>本次扫码是否允许直接注入。</summary>
    public bool IsInjectable => Gs1.IsInjectable;
}
