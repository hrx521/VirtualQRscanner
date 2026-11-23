using System.Text;
using VScan.Core.Gs1;
using VScan.Core.Models;

namespace VScan.Core.Tests;

public class Gs1ParserTests
{
    /// <summary>UdiScannerDemo 实测报文：01+14、11+6、17+6、10+变长+GS、21+变长。</summary>
    private const string DemoFrame = "0106921041411591112304191728041810B23100613\u001D2100226";

    private const string DemoCanonical = "(01)06921041411591(11)230419(17)280418(10)B23100613(21)00226";

    private static readonly Gs1Parser Parser = Gs1Parser.Default;

    private static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);

    [Fact]
    public void Parse_DemoRawFrame_MatchesLegacyCanonical()
    {
        var result = Parser.Parse(Bytes(DemoFrame));

        Assert.Equal(ParseFidelity.Exact, result.Fidelity);
        Assert.Equal(DemoCanonical, result.Canonical);
        Assert.Equal(5, result.Elements.Count);
        Assert.True(result.HasGroupSeparator);

        var lot = Assert.Single(result.Elements, e => e.Ai == "10");
        Assert.Equal("B23100613", lot.Value);
        Assert.True(lot.TerminatedByGs);

        var serial = Assert.Single(result.Elements, e => e.Ai == "21");
        Assert.Equal("00226", serial.Value);
        Assert.False(serial.TerminatedByGs);
    }

    [Fact]
    public void Parse_BracketFormattedFrame_PassesThrough()
    {
        var result = Parser.Parse("(01)06921041411591(10)B23100613");

        Assert.Equal(ParseFidelity.Exact, result.Fidelity);
        Assert.Equal("(01)06921041411591(10)B23100613", result.Canonical);
        Assert.Equal(2, result.Elements.Count);
    }

    [Fact]
    public void Parse_LeadingNoise_IsSkipped()
    {
        var frame = new byte[] { 0x0A, 0x00, 0x0D }.Concat(Bytes(DemoFrame)).ToArray();

        var result = Parser.Parse(frame);

        Assert.Equal(DemoCanonical, result.Canonical);
    }

    [Fact]
    public void Parse_AimPrefix_IsCaptured()
    {
        var result = Parser.Parse(Bytes("]d2" + DemoFrame));

        Assert.Equal("]d2", result.AimSymbologyId);
        Assert.Equal(DemoCanonical, result.Canonical);
    }

    [Fact]
    public void Parse_AllFixedLengthWithoutGs_IsExact()
    {
        var result = Parser.Parse(Bytes("010692104141159111230419"));

        Assert.Equal(ParseFidelity.Exact, result.Fidelity);
        Assert.Equal("(01)06921041411591(11)230419", result.Canonical);
        Assert.Equal(2, result.Elements.Count);
    }

    [Fact]
    public void Parse_LostGroupSeparator_ReconstructsLotAndSerial()
    {
        // 扫码枪会输出 10B23100613<GS>2100226，这里故意去掉 GS
        var result = Parser.Parse(Bytes("010692104141159110B231006132100226"));

        Assert.Equal(ParseFidelity.Reconstructed, result.Fidelity);
        Assert.False(result.HasGroupSeparator);
        Assert.Equal(3, result.Elements.Count);
        Assert.Equal("B23100613", result.GetValue("10"));
        Assert.Equal("00226", result.GetValue("21"));
        Assert.Contains(result.Warnings, w => w.Code == "reconstructed");
    }

    [Fact]
    public void Parse_LongLotWithoutGs_IsNotOverSplit()
    {
        var result = Parser.Parse(Bytes("010692104141159110LOT12345"));

        Assert.Equal(ParseFidelity.Exact, result.Fidelity);
        Assert.Equal("LOT12345", result.GetValue("10"));
        Assert.Equal(2, result.Elements.Count);
    }

    [Fact]
    public void Parse_UnknownAi_StrictStops_LenientSkips()
    {
        const string frame = "010692104141159199ABC10LOT1";

        var strict = Parser.Parse(Bytes(frame), new Gs1ParseOptions { StrictMode = true });
        Assert.Equal(ParseFidelity.Partial, strict.Fidelity);
        Assert.Single(strict.Elements);

        var lenient = Parser.Parse(Bytes(frame), new Gs1ParseOptions { StrictMode = false });
        Assert.Equal(ParseFidelity.Partial, lenient.Fidelity);
        Assert.Equal(2, lenient.Elements.Count);
        Assert.Equal("LOT1", lenient.GetValue("10"));
    }

    [Fact]
    public void Parse_InvalidCheckDigit_FlagsElementButKeepsCanonical()
    {
        var result = Parser.Parse(Bytes("010692104141159211230419"));

        Assert.Equal(ParseFidelity.Exact, result.Fidelity);
        Assert.False(result.Elements[0].IsValid);
        Assert.Equal("check-digit", result.Elements[0].Error);
        Assert.Contains(result.Warnings, w => w.Code == "invalid-value");
        Assert.Equal("(01)06921041411592(11)230419", result.Canonical);
    }

    [Fact]
    public void Parse_InvalidAsPartial_WhenConfigured()
    {
        var result = Parser.Parse(
            Bytes("010692104141159211230419"),
            new Gs1ParseOptions { TreatInvalidAsPartial = true });

        Assert.Equal(ParseFidelity.Partial, result.Fidelity);
        Assert.False(result.IsInjectable);
    }

    [Fact]
    public void Parse_EmptyInput_IsFailed()
    {
        var result = Parser.Parse(Array.Empty<byte>());

        Assert.Equal(ParseFidelity.Failed, result.Fidelity);
        Assert.Empty(result.Elements);
    }

    [Fact]
    public void Parse_RandomBytes_NeverThrows()
    {
        var random = new Random(20261123);

        for (int i = 0; i < 300; i++)
        {
            var data = new byte[random.Next(0, 80)];
            random.NextBytes(data);

            var result = Parser.Parse(data);

            Assert.NotNull(result);
            Assert.NotNull(result.Canonical);
            Assert.NotNull(result.Elements);
        }
    }

    [Theory]
    [InlineData("06921041411591", true)]
    [InlineData("06921041411592", false)]
    [InlineData("12345670", true)]
    [InlineData("12345678", false)]
    public void CheckDigit_IsValidated(string digits, bool expected)
    {
        Assert.Equal(expected, Gs1Validators.HasValidCheckDigit(digits));
    }

    [Theory]
    [InlineData("280418", 2028, 4, 18)]
    [InlineData("280400", 2028, 4, 30)]
    [InlineData("240229", 2024, 2, 29)]
    [InlineData("230229", 0, 0, 0)]
    public void Date6_FollowsGs1Rules(string value, int year, int month, int day)
    {
        var date = Gs1Validators.ParseDate6(value);

        if (year == 0)
        {
            Assert.Null(date);
        }
        else
        {
            Assert.Equal(new DateOnly(year, month, day), date);
        }
    }
}
