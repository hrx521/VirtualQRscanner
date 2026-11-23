namespace VScan.Core.Models;

/// <summary>
/// 一次解码的物理结果。设计目标：尽量贴近扫码枪输出的字节流，
/// 使 PC 端可以用与串口扫码枪完全相同的解析逻辑处理。
/// </summary>
public sealed record ScanCode
{
    /// <summary>码制名称，例如 DataMatrix / QRCode / Code128 / EAN13。</summary>
    public required string Symbology { get; init; }

    /// <summary>AIM 码制标识符，例如 "]d2"（DataMatrix + FNC1 首位）；无则为 null。</summary>
    public string? AimSymbologyId { get; init; }

    /// <summary>
    /// 解码后的数据字节（含 0x1D 分隔符）。解码器无法给出时为 null，
    /// 此时以 <see cref="Text"/> 的 UTF-8 字节代替。
    /// </summary>
    public byte[]? RawBytes { get; init; }

    /// <summary>解码文本；FNC1 统一归一化为 '\u001D'。</summary>
    public required string Text { get; init; }

    /// <summary>是否为 GS1 格式（FNC1 位于首位）。</summary>
    public bool Fnc1FirstPosition { get; init; }

    /// <summary>解码引擎标识，例如 mlkit-bundled / zxing / zxing-cpp。</summary>
    public required string Engine { get; init; }

    /// <summary>单帧解码耗时（毫秒）。</summary>
    public int DecodeMs { get; init; }

    public DateTimeOffset CapturedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>取得可用于解析 / 传输的字节序列。</summary>
    public ReadOnlySpan<byte> GetPayloadBytes()
        => RawBytes ?? System.Text.Encoding.UTF8.GetBytes(Text);
}
