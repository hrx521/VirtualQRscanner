using VScan.Core.Gs1;
using VScan.Core.Models;

namespace VScan.Core.Udi;

/// <summary>把 GS1 解析结果映射为 UDI 结构。首期只处理 GS1 体系。</summary>
public static class UdiBuilder
{
    private static readonly HashSet<string> MappedAis = new(StringComparer.Ordinal)
    {
        "01", "10", "11", "17", "21", "30",
    };

    public static UdiRecord Build(Gs1ParseResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Elements.Count == 0)
        {
            return UdiRecord.Empty;
        }

        string? gtin = result.GetValue("01");
        var extra = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var element in result.Elements)
        {
            if (!MappedAis.Contains(element.Ai))
            {
                extra[element.Ai] = element.Value;
            }
        }

        return new UdiRecord
        {
            Di = gtin,
            Gtin = gtin,
            Lot = result.GetValue("10"),
            Serial = result.GetValue("21"),
            ManufactureDate = Gs1Validators.ParseDate6(result.GetValue("11")),
            ExpiryDate = Gs1Validators.ParseDate6(result.GetValue("17")),
            Quantity = int.TryParse(result.GetValue("30"), out int quantity) ? quantity : null,
            CodeSystem = gtin is not null ? "GS1" : "UNKNOWN",
            Extra = extra,
        };
    }
}
