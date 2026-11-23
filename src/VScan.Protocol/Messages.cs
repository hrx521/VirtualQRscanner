namespace VScan.Protocol;

public sealed record HelloBody
{
    public required string DeviceId { get; init; }
    public required string DeviceName { get; init; }
    public required string AppVersion { get; init; }
    public int ProtoMin { get; init; } = ProtocolVersion.Current;
    public int ProtoMax { get; init; } = ProtocolVersion.Current;

    /// <summary>已配对时携带；首次配对为 null。</summary>
    public string? DeviceToken { get; init; }

    public IReadOnlyList<string> Caps { get; init; } = [];
}

public sealed record HelloOkBody
{
    public required string SessionId { get; init; }
    public required string PcId { get; init; }
    public required string PcName { get; init; }
    public long ServerTime { get; init; }
    public int ProtoVersion { get; init; } = ProtocolVersion.Current;
    public IReadOnlyList<string> Caps { get; init; } = [];
}

public sealed record PairRequestBody
{
    public required string Token { get; init; }
    public required string DeviceId { get; init; }
    public required string DeviceName { get; init; }
}

public sealed record PairOkBody
{
    public required string DeviceToken { get; init; }
    public required string PcId { get; init; }
    public required string PcName { get; init; }
}

public sealed record PairRejectBody
{
    public required string Reason { get; init; }
}

public sealed record ScanElementDto
{
    public required string Ai { get; init; }
    public required string Value { get; init; }
    public bool Fixed { get; init; }
    public bool GsTerminated { get; init; }
    public bool Valid { get; init; }
}

public sealed record Gs1WarningDto
{
    public required string Code { get; init; }
    public required string Message { get; init; }
}

public sealed record Gs1Dto
{
    public required string Fidelity { get; init; }
    public required string Canonical { get; init; }
    public IReadOnlyList<ScanElementDto> Elements { get; init; } = [];
    public IReadOnlyList<Gs1WarningDto> Warnings { get; init; } = [];
    public bool HasGroupSeparator { get; init; }
}

public sealed record UdiDto
{
    public string? Di { get; init; }
    public string? Gtin { get; init; }
    public string? Lot { get; init; }
    public string? Ser { get; init; }
    public string? Mfg { get; init; }
    public string? Exp { get; init; }
    public int? Qty { get; init; }
    public required string System { get; init; }
}

/// <summary>核心消息：一次扫码结果。</summary>
public sealed record ScanBody
{
    public required string ScanId { get; init; }
    public required string Symbology { get; init; }
    public string? Aim { get; init; }
    public bool Fnc1 { get; init; }
    public required string Engine { get; init; }
    public int DecodeMs { get; init; }

    /// <summary>数据字节的十六进制（不含分隔空格）。</summary>
    public required string RawHex { get; init; }

    /// <summary>文本形式，FNC1 为 \u001D。</summary>
    public required string Text { get; init; }

    public Gs1Dto? Gs1 { get; init; }
    public UdiDto? Udi { get; init; }
    public long ScannedAt { get; init; }
    public bool Offline { get; init; }
}

public static class AckResults
{
    public const string Injected = "injected";
    public const string Queued = "queued";
    public const string Skipped = "skipped";
    public const string Failed = "failed";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Injected, Queued, Skipped, Failed,
    };
}

public sealed record ScanAckBody
{
    public required string ScanId { get; init; }
    public required string Result { get; init; }
    public string? Text { get; init; }
    public long ElapsedMs { get; init; }
    public string? Error { get; init; }

    /// <summary>注入时刻的前台进程名，仅用于记录。</summary>
    public string? TargetProcess { get; init; }

    public int QueueDepth { get; init; }
}

public sealed record ControlBody
{
    public required string Action { get; init; }
    public string? Reason { get; init; }
}

public sealed record ErrorBody
{
    public required string Code { get; init; }
    public required string Message { get; init; }
}

public sealed record ByeBody
{
    public required string Reason { get; init; }
}

/// <summary>错误码（与 03-通信协议 文档一致）。</summary>
public static class ErrorCodes
{
    public const string VersionMismatch = "E001";
    public const string AuthFailed = "E002";
    public const string PairTokenExpired = "E003";
    public const string NotPaired = "E004";
    public const string Malformed = "E005";
    public const string PayloadTooLarge = "E006";
    public const string UnsupportedType = "E007";
    public const string InjectFailed = "E008";
    public const string RateLimited = "E009";
    public const string ServerBusy = "E010";
    public const string TlsFingerprintMismatch = "E011";
}
