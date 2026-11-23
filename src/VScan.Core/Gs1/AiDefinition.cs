namespace VScan.Core.Gs1;

/// <summary>AI 定义。来自 gs1-ai-table.json，可整体替换而无需改代码。</summary>
public sealed record AiDefinition
{
    /// <summary>应用标识符，2–4 位数字。</summary>
    public required string Ai { get; init; }

    /// <summary>人类可读名称，仅用于展示与日志。</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>定长值长度；0 表示变长。</summary>
    public int Fixed { get; init; }

    /// <summary>变长值最小长度。</summary>
    public int Min { get; init; } = 1;

    /// <summary>变长值最大长度。</summary>
    public int Max { get; init; }

    /// <summary>校验器名称：gtin14 / gln13 / giai18 / gsrn18 / date6 / datetime10 / numeric / null。</summary>
    public string? Validator { get; init; }

    /// <summary>映射到 UdiRecord 的字段名，可为 null。</summary>
    public string? Field { get; init; }

    /// <summary>同一码内是否允许重复出现（影响无分隔符回溯时的评分）。</summary>
    public bool Repeatable { get; init; }

    public bool IsFixedLength => Fixed > 0;

    /// <summary>定长返回 Fixed，变长返回 Max。</summary>
    public int MaxLength => Fixed > 0 ? Fixed : Max;
}
