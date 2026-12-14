using System.Text;
using VScan.Core.Models;
using Xamarin.Google.MLKit.Vision.BarCode;
using Xamarin.Google.MLKit.Vision.Barcode.Common;

namespace VScan.Phone.Services;

/// <summary>
/// ML Kit Barcode 结果到领域候选的统一映射。相机分析器与调试基准必须走同一套映射，
/// 否则 S2/S3 的基准结论不能代表实际扫码路径。
/// </summary>
internal static class MlKitBarcodeMapper
{
    public const string Engine = "mlkit-bundled";

    public static BarcodeScannerOptions CreateOptions()
    {
        int[] formats = SupportedFormats();
        var builder = new BarcodeScannerOptions.Builder();
        builder.SetBarcodeFormats(formats[0], formats[1..]);
        return builder.Build()!;
    }

    public static int[] SupportedFormats() =>
    [
        Barcode.FormatDataMatrix,
        Barcode.FormatQrCode,
        Barcode.FormatCode128,
        Barcode.FormatCode39,
        Barcode.FormatEan13,
        Barcode.FormatEan8,
        Barcode.FormatItf,
    ];

    public static string MapSymbology(int format) => format switch
    {
        Barcode.FormatDataMatrix => "DataMatrix",
        Barcode.FormatQrCode => "QRCode",
        Barcode.FormatCode128 => "Code128",
        Barcode.FormatCode39 => "Code39",
        Barcode.FormatCode93 => "Code93",
        Barcode.FormatEan13 => "EAN13",
        Barcode.FormatEan8 => "EAN8",
        Barcode.FormatItf => "ITF",
        Barcode.FormatPdf417 => "PDF417",
        Barcode.FormatAztec => "Aztec",
        Barcode.FormatUpcA => "UPCA",
        Barcode.FormatUpcE => "UPCE",
        Barcode.FormatCodabar => "Codabar",
        _ => "Unknown",
    };

    /// <summary>
    /// rawValue 只在 UTF-8 编码时可用；否则用 rawBytes 按 Latin-1 兜底。
    /// 拿不到任何文本的条码（例如 FNC2/3/4）直接丢弃。
    /// </summary>
    public static DecodedBarcode? ToCandidate(Barcode barcode, int decodeMs, DateTimeOffset capturedAt)
    {
        ArgumentNullException.ThrowIfNull(barcode);

        string? text = barcode.RawValue;
        if (string.IsNullOrEmpty(text))
        {
            byte[]? raw = barcode.GetRawBytes();
            if (raw is null || raw.Length == 0)
            {
                return null;
            }

            text = Encoding.Latin1.GetString(raw);
        }

        return new DecodedBarcode
        {
            Text = text,
            Symbology = MapSymbology(barcode.Format),
            Engine = Engine,
            DecodeMs = decodeMs,
            CapturedAt = capturedAt,
        };
    }

    public static List<DecodedBarcode> ToCandidates(
        IEnumerable<Barcode> barcodes,
        int decodeMs,
        DateTimeOffset capturedAt)
    {
        ArgumentNullException.ThrowIfNull(barcodes);

        var candidates = new List<DecodedBarcode>();
        foreach (Barcode barcode in barcodes)
        {
            DecodedBarcode? candidate = ToCandidate(barcode, decodeMs, capturedAt);
            if (candidate is not null)
            {
                candidates.Add(candidate);
            }
        }

        return candidates;
    }
}
