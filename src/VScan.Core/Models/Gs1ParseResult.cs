namespace VScan.Core.Models;

/// <summary>GS1 解析的保真等级。注入策略据此决定"直接打 / 需确认 / 不打"。</summary>
public enum ParseFidelity
{
    /// <summary>完全无法解析。</summary>
    Failed = 0,

    /// <summary>解析出了部分字段，但存在非法段或未消费完的字节。</summary>
    Partial = 1,

    /// <summary>输入丢失了 GS 分隔符，通过回溯推断得到的分段。</summary>
    Reconstructed = 2,

    /// <summary>分隔符完整、字段全部通过校验。</summary>
    Exact = 3,
}

/// <summary>解析过程中的非致命问题。</summary>
/// <param name="Code">机器可读的问题码，例如 unknown-ai / check-digit / date-invalid。</param>
/// <param name="Message">面向人的描述。</param>
/// <param name="Position">出问题的字节偏移，未知为 -1。</param>
public sealed record ParseWarning(string Code, string Message, int Position = -1);

/// <summary>一个 AI 段。</summary>
public sealed record Gs1Element(
    string Ai,
    string Value,
    int Offset,
    int Length,
    bool FixedLength,
    bool TerminatedByGs,
    bool IsValid,
    string? Error)
{
    /// <summary>标准化展示形式，如 (01)06921041411591。</summary>
    public string ToCanonical() => $"({Ai}){Value}";
}

/// <summary>GS1 解析结果。</summary>
public sealed record Gs1ParseResult
{
    public required IReadOnlyList<Gs1Element> Elements { get; init; }

    public required ParseFidelity Fidelity { get; init; }

    /// <summary>与 UdiScannerDemo 输出逐字符一致的规范串，如 (01)...(10)...(21)...。</summary>
    public required string Canonical { get; init; }

    /// <summary>去除控制字符后的原始文本。</summary>
    public required string RawText { get; init; }

    public IReadOnlyList<ParseWarning> Warnings { get; init; } = [];

    public string? AimSymbologyId { get; init; }

    /// <summary>原始输入中是否出现过 0x1D 分隔符。</summary>
    public bool HasGroupSeparator { get; init; }

    /// <summary>按 AI 取第一个值。</summary>
    public string? GetValue(string ai)
        => Elements.FirstOrDefault(e => e.Ai == ai)?.Value;

    public bool IsInjectable
        => Fidelity is ParseFidelity.Exact or ParseFidelity.Reconstructed;
}
