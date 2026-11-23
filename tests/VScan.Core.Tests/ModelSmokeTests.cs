using VScan.Core.Models;

namespace VScan.Core.Tests;

public class ModelSmokeTests
{
    [Fact]
    public void ScanResult_RawHex_PrefersRawBytes()
    {
        var code = new ScanCode
        {
            Symbology = "DataMatrix",
            Engine = "test",
            Text = "A\u001DB",
            RawBytes = [0x41, 0x1D, 0x42],
        };

        var result = new ScanResult
        {
            ScanId = "s1",
            Code = code,
            Gs1 = new Gs1ParseResult
            {
                Elements = [],
                Fidelity = ParseFidelity.Failed,
                Canonical = string.Empty,
                RawText = code.Text,
            },
            Udi = UdiRecord.Empty,
            DeviceId = "dev",
        };

        Assert.Equal("411D42", result.RawHex);
        Assert.False(result.IsInjectable);
    }

    [Fact]
    public void Gs1ParseResult_IsInjectable_ForExactAndReconstructed()
    {
        static Gs1ParseResult Make(ParseFidelity fidelity) => new()
        {
            Elements = [],
            Fidelity = fidelity,
            Canonical = string.Empty,
            RawText = string.Empty,
        };

        Assert.True(Make(ParseFidelity.Exact).IsInjectable);
        Assert.True(Make(ParseFidelity.Reconstructed).IsInjectable);
        Assert.False(Make(ParseFidelity.Partial).IsInjectable);
        Assert.False(Make(ParseFidelity.Failed).IsInjectable);
    }
}
