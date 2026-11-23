using VScan.Core.Gs1;
using VScan.Core.Models;
using VScan.Core.Udi;

namespace VScan.Protocol;

/// <summary>Core 模型与协议 DTO 的互转。</summary>
public static class ScanMapper
{
    public static ScanBody ToBody(ScanResult result, bool offline = false)
    {
        ArgumentNullException.ThrowIfNull(result);

        return new ScanBody
        {
            ScanId = result.ScanId,
            Symbology = result.Code.Symbology,
            Aim = result.Code.AimSymbologyId,
            Fnc1 = result.Code.Fnc1FirstPosition,
            Engine = result.Code.Engine,
            DecodeMs = result.Code.DecodeMs,
            RawHex = Convert.ToHexString(result.Code.GetPayloadBytes()),
            Text = result.Code.Text,
            ScannedAt = result.ScannedAt.ToUnixTimeMilliseconds(),
            Offline = offline,
            Gs1 = ToDto(result.Gs1),
            Udi = ToDto(result.Udi),
        };
    }

    /// <summary>
    /// 还原为 Core 模型。PC 端不信任手机端算出的解析结果，
    /// 一律用 RawHex 重新解析（两端共用 VScan.Core，避免版本漂移）。
    /// </summary>
    public static ScanResult ToCore(ScanBody body, Gs1Parser? parser = null)
    {
        ArgumentNullException.ThrowIfNull(body);

        byte[] bytes = ParseHex(body.RawHex);
        var code = new ScanCode
        {
            Symbology = body.Symbology,
            AimSymbologyId = body.Aim,
            RawBytes = bytes,
            Text = body.Text,
            Fnc1FirstPosition = body.Fnc1,
            Engine = body.Engine,
            DecodeMs = body.DecodeMs,
            CapturedAt = DateTimeOffset.FromUnixTimeMilliseconds(body.ScannedAt),
        };

        var gs1 = (parser ?? Gs1Parser.Default).Parse(bytes);
        return new ScanResult
        {
            ScanId = body.ScanId,
            Code = code,
            Gs1 = gs1,
            Udi = UdiBuilder.Build(gs1),
            DeviceId = string.Empty,
            ScannedAt = code.CapturedAt,
        };
    }

    public static byte[] ParseHex(string? rawHex)
    {
        if (string.IsNullOrWhiteSpace(rawHex))
        {
            return [];
        }

        string compact = rawHex.Replace(" ", string.Empty, StringComparison.Ordinal);
        try
        {
            return Convert.FromHexString(compact);
        }
        catch (FormatException)
        {
            return [];
        }
    }

    private static Gs1Dto ToDto(Gs1ParseResult result) => new()
    {
        Fidelity = result.Fidelity.ToString(),
        Canonical = result.Canonical,
        HasGroupSeparator = result.HasGroupSeparator,
        Elements = [.. result.Elements.Select(e => new ScanElementDto
        {
            Ai = e.Ai,
            Value = e.Value,
            Fixed = e.FixedLength,
            GsTerminated = e.TerminatedByGs,
            Valid = e.IsValid,
        })],
        Warnings = [.. result.Warnings.Select(w => new Gs1WarningDto { Code = w.Code, Message = w.Message })],
    };

    private static UdiDto ToDto(UdiRecord record) => new()
    {
        Di = record.Di,
        Gtin = record.Gtin,
        Lot = record.Lot,
        Ser = record.Serial,
        Mfg = record.ManufactureDate?.ToString("yyyy-MM-dd"),
        Exp = record.ExpiryDate?.ToString("yyyy-MM-dd"),
        Qty = record.Quantity,
        System = record.CodeSystem,
    };
}
