using System.Text;
using VScan.Core.Gs1;
using VScan.Core.Models;
using VScan.Core.Udi;

namespace VScan.Core.Tests;

public class UdiBuilderTests
{
    private const string DemoFrame = "0106921041411591112304191728041810B23100613\u001D2100226";

    [Fact]
    public void Build_MapsUdiFields()
    {
        var parsed = Gs1Parser.Default.Parse(Encoding.ASCII.GetBytes(DemoFrame));

        var udi = UdiBuilder.Build(parsed);

        Assert.Equal("GS1", udi.CodeSystem);
        Assert.Equal("06921041411591", udi.Di);
        Assert.Equal("06921041411591", udi.Gtin);
        Assert.Equal("B23100613", udi.Lot);
        Assert.Equal("00226", udi.Serial);
        Assert.Equal(new DateOnly(2023, 4, 19), udi.ManufactureDate);
        Assert.Equal(new DateOnly(2028, 4, 18), udi.ExpiryDate);
        Assert.Null(udi.Quantity);
    }

    [Fact]
    public void Build_ReadsQuantity()
    {
        var parsed = Gs1Parser.Default.Parse(Encoding.ASCII.GetBytes("01069210414115913012"));

        var udi = UdiBuilder.Build(parsed);

        Assert.Equal(12, udi.Quantity);
    }

    [Fact]
    public void Build_KeepsUnmappedAisInExtra()
    {
        var parsed = Gs1Parser.Default.Parse(Encoding.ASCII.GetBytes("0106921041411591240ABC123"));

        var udi = UdiBuilder.Build(parsed);

        Assert.Equal("ABC123", udi.Extra["240"]);
    }

    [Fact]
    public void Build_OnEmptyParse_ReturnsUnknown()
    {
        var parsed = Gs1Parser.Default.Parse(Array.Empty<byte>());

        var udi = UdiBuilder.Build(parsed);

        Assert.Equal("UNKNOWN", udi.CodeSystem);
        Assert.Null(udi.Di);
    }

    [Fact]
    public void AiTable_DefaultIsHealthy()
    {
        var errors = AiTable.Default.Validate();

        Assert.Empty(errors);
        Assert.True(AiTable.Default.Count >= 30);
    }

    [Fact]
    public void AiTable_MatchesLongestAiFirst()
    {
        // "240" 是三位 AI，不应被识别为 "24"（不存在）或 "2"（不存在）
        var matched = AiTable.Default.TryMatch(Encoding.ASCII.GetBytes("240ABC123"), 0, out var ai);

        Assert.True(matched);
        Assert.Equal("240", ai.Ai);
    }
}
