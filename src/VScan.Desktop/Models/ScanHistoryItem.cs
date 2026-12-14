namespace VScan.Desktop.Models;

/// <summary>历史记录中的一条扫码。</summary>
public sealed class ScanHistoryItem
{
    public required string Time { get; init; }
    public required string Canonical { get; init; }
    public required string Result { get; init; }
    public required string Lot { get; init; }
    public required string Exp { get; init; }
    public required string RawHex { get; init; }
    public required string Process { get; init; }
    public required string Device { get; init; }

    public string Display => $"{Time}  {Canonical}  [{Result}]";
    public string Detail => $"批号: {Lot}  有效期: {Exp}  来源: {Device}  去向: {Process}";
}
