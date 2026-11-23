namespace VScan.Core.Gs1;

/// <summary>解析参数。</summary>
public sealed record Gs1ParseOptions
{
    /// <summary>严格模式：遇到未知 AI 立即终止（与 UdiScannerDemo 行为一致）。关闭后跳过并继续。</summary>
    public bool StrictMode { get; init; } = true;

    /// <summary>输入没有 0x1D 分隔符时，是否尝试回溯推断分段。</summary>
    public bool AllowReconstruction { get; init; } = true;

    /// <summary>字段校验失败（如 GTIN 校验位错）是否降级为 Partial（默认只记警告）。</summary>
    public bool TreatInvalidAsPartial { get; init; }

    /// <summary>最多解析多少个 AI 段。</summary>
    public int MaxElements { get; init; } = 64;

    public static Gs1ParseOptions Default { get; } = new();
}
