using System.Text;
using VScan.Core.Models;

namespace VScan.Core.Tests;

public class BarcodeCandidateSelectorTests
{
    private const string UdiFrame = "\u001D0106921054651540112211241727112310B22112401";
    private const string UdiCanonical = "(01)06921054651540(11)221124(17)271123(10)B22112401";

    [Fact]
    public void Select_PrefersGs1OverUrlQr()
    {
        DecodedBarcode[] candidates =
        [
            new()
            {
                Text = "http://www.128315.org?code=2581-065032591186911",
                Symbology = "QRCode",
                Engine = "test",
            },
            new()
            {
                Text = UdiFrame,
                Symbology = "DataMatrix",
                Engine = "test",
            },
        ];

        ScanResult? result = BarcodeCandidateSelector.Select(candidates);

        Assert.NotNull(result);
        Assert.Equal(UdiCanonical, result.Gs1.Canonical);
        Assert.True(result.IsInjectable);
        Assert.Equal("DataMatrix", result.Code.Symbology);
        Assert.Equal("test", result.Code.Engine);
    }

    [Fact]
    public void Create_PreservesGroupSeparatorBytes()
    {
        // 样码 003：AI (10) 后面有 GS，再接 AI (21)。GS 必须原样进入 rawHex。
        const string frame = "\u001D010692104148978111221105172411041042301002\u001D21008960";
        var candidate = new DecodedBarcode
        {
            Text = frame,
            Symbology = "DataMatrix",
            Engine = "mlkit-bundled",
            DecodeMs = 37,
            CapturedAt = new DateTimeOffset(2026, 12, 14, 19, 0, 0, TimeSpan.FromHours(8)),
        };

        ScanResult result = BarcodeCandidateSelector.Create(candidate, scanId: "fixed-id");

        Assert.Equal("fixed-id", result.ScanId);
        Assert.Equal(Convert.ToHexString(Encoding.Latin1.GetBytes(frame)), Convert.ToHexString(result.Code.RawBytes!));
        Assert.Equal(0x1D, result.Code.RawBytes![0]);
        Assert.Equal(0x1D, result.Code.RawBytes[43]);
        Assert.True(result.Code.Fnc1FirstPosition);
        Assert.Equal(37, result.Code.DecodeMs);
        Assert.Equal(candidate.CapturedAt, result.ScannedAt);
        Assert.Equal("(01)06921041489781(11)221105(17)241104(10)42301002(21)008960", result.Gs1.Canonical);
        Assert.Equal(ParseFidelity.Exact, result.Gs1.Fidelity);
    }

    [Fact]
    public void Create_EncodesNonLatinTextAsUtf8()
    {
        var candidate = new DecodedBarcode
        {
            Text = "货位A-01",
            Symbology = "QRCode",
            Engine = "test",
        };

        ScanResult result = BarcodeCandidateSelector.Create(candidate, scanId: "x");

        Assert.Equal(Encoding.UTF8.GetBytes(candidate.Text), result.Code.RawBytes);
        Assert.False(result.Gs1.IsInjectable);
        Assert.Equal("QRCode", result.Code.Symbology);
    }

    [Fact]
    public void Select_EmptyCandidates_ReturnsNull()
    {
        Assert.Null(BarcodeCandidateSelector.Select([]));
    }

    [Fact]
    public void Select_PrefersExactOverReconstructed()
    {
        // 同一组 AI：一条含 GS 分隔符（精确），一条缺 GS（只能回溯重建）。
        const string exact = "\u001D010692104148978111221105172411041042301002\u001D21008960";
        const string reconstructed = "\u001D01069210414897811122110517241104104230100221008960";

        DecodedBarcode[] candidates =
        [
            new() { Text = reconstructed, Symbology = "DataMatrix", Engine = "test" },
            new() { Text = exact, Symbology = "DataMatrix", Engine = "test" },
        ];

        ScanResult? result = BarcodeCandidateSelector.Select(candidates);

        Assert.NotNull(result);
        Assert.Equal(ParseFidelity.Exact, result.Gs1.Fidelity);
        Assert.True(result.Code.Fnc1FirstPosition);
    }

    [Fact]
    public void Select_SkipsEmptyCandidates()
    {
        DecodedBarcode[] candidates =
        [
            new() { Text = string.Empty, Symbology = "QRCode", Engine = "test" },
            new() { Text = "0106921054651540112211241727112310B22112401", Symbology = "DataMatrix", Engine = "test" },
        ];

        ScanResult? result = BarcodeCandidateSelector.Select(candidates);

        Assert.NotNull(result);
        Assert.Equal("DataMatrix", result.Code.Symbology);
    }
}
