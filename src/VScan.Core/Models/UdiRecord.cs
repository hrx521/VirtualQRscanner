namespace VScan.Core.Models;

/// <summary>UDI 结构化结果。首期覆盖 GS1；HIBC/ICCBBA/MA 预留。</summary>
public sealed record UdiRecord
{
    /// <summary>器械标识（GS1 体系即 (01) GTIN）。</summary>
    public string? Di { get; init; }

    public string? Gtin { get; init; }

    /// <summary>(10) 批号。</summary>
    public string? Lot { get; init; }

    /// <summary>(21) 序列号。</summary>
    public string? Serial { get; init; }

    /// <summary>(11) 生产日期。</summary>
    public DateOnly? ManufactureDate { get; init; }

    /// <summary>(17) 有效期。</summary>
    public DateOnly? ExpiryDate { get; init; }

    /// <summary>(30) 数量。</summary>
    public int? Quantity { get; init; }

    /// <summary>编码体系：GS1 / HIBC / ICCBBA / MA / UNKNOWN。</summary>
    public required string CodeSystem { get; init; }

    /// <summary>其余 AI 的原始值，键为 AI 字符串。</summary>
    public IReadOnlyDictionary<string, string> Extra { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// 是否具备完整 UDI 结构：GS1、有 DI(01)，且至少有一个生产标识
    /// （批号 10 / 序列号 21 / 生产日期 11 / 有效期 17）。
    /// 数量 (30) 与未映射 AI 不单独视为生产标识。
    /// </summary>
    public bool IsComplete
        => string.Equals(CodeSystem, "GS1", StringComparison.Ordinal)
           && !string.IsNullOrWhiteSpace(Di)
           && (!string.IsNullOrWhiteSpace(Lot)
               || !string.IsNullOrWhiteSpace(Serial)
               || ManufactureDate is not null
               || ExpiryDate is not null);

    public static UdiRecord Empty { get; } = new() { CodeSystem = "UNKNOWN" };
}
