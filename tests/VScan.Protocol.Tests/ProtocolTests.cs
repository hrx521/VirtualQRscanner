using System.Text;
using System.Text.Json;
using VScan.Core.Gs1;
using VScan.Core.Models;
using VScan.Core.Udi;
using VScan.Protocol;

namespace VScan.Protocol.Tests;

public class ProtocolTests
{
    private const string DemoFrame = "0106921041411591112304191728041810B23100613\u001D2100226";
    private const string DemoCanonical = "(01)06921041411591(11)230419(17)280418(10)B23100613(21)00226";

    private static ScanResult BuildResult(string scanId = "scan-1")
    {
        byte[] bytes = Encoding.ASCII.GetBytes(DemoFrame);
        var code = new ScanCode
        {
            Symbology = "DataMatrix",
            Engine = "unit-test",
            Text = DemoFrame,
            RawBytes = bytes,
            Fnc1FirstPosition = true,
            DecodeMs = 42,
            CapturedAt = DateTimeOffset.FromUnixTimeMilliseconds(1763889600100),
        };

        var gs1 = Gs1Parser.Default.Parse(bytes);
        return new ScanResult
        {
            ScanId = scanId,
            Code = code,
            Gs1 = gs1,
            Udi = UdiBuilder.Build(gs1),
            DeviceId = "ph-test",
            ScannedAt = code.CapturedAt,
        };
    }

    [Fact]
    public void Envelope_RoundTrips_ScanBody()
    {
        var result = BuildResult();
        var body = ScanMapper.ToBody(result);

        var envelope = Envelope.Create(MessageTypes.Scan, body, "ph-test", seq: 7);
        string json = ProtocolCodec.Serialize(envelope);

        Assert.True(ProtocolCodec.TryParse(json, out var parsed, out string? error), error);
        Assert.NotNull(parsed);
        Assert.Equal(MessageTypes.Scan, parsed!.Type);
        Assert.Equal(7, parsed.Seq);
        Assert.Equal("ph-test", parsed.From);
        Assert.Equal(32, parsed.Id.Length);

        var roundTripped = ProtocolCodec.ReadBody<ScanBody>(parsed);
        Assert.NotNull(roundTripped);
        Assert.Equal(body.ScanId, roundTripped!.ScanId);
        Assert.Equal(body.RawHex, roundTripped.RawHex);
        Assert.Equal(DemoCanonical, roundTripped.Gs1!.Canonical);
        Assert.Equal("06921041411591", roundTripped.Udi!.Di);
        Assert.Equal("2028-04-18", roundTripped.Udi.Exp);
    }

    [Fact]
    public void Json_UsesCamelCase_AndOmitsNulls()
    {
        var envelope = Envelope.Create(
            MessageTypes.Hello,
            new HelloBody { DeviceId = "d", DeviceName = "n", AppVersion = "0.1.0" },
            "ph");

        string json = ProtocolCodec.Serialize(envelope);

        Assert.Contains("\"type\":\"hello\"", json);
        Assert.Contains("\"deviceId\":\"d\"", json);
        Assert.DoesNotContain("deviceToken", json);
    }

    [Fact]
    public void Json_UnknownFields_AreIgnored()
    {
        const string json = """
            {"v":1,"type":"ping","id":"abc","ts":1,"seq":0,"from":"ph","future":{"x":1}}
            """;

        Assert.True(ProtocolCodec.TryParse(json, out var envelope, out string? error), error);
        Assert.Equal(MessageTypes.Ping, envelope!.Type);
        Assert.Empty(ProtocolValidator.Validate(envelope));
    }

    [Fact]
    public void Mapper_ReparsesFromRawHex_AndMatchesCanonical()
    {
        var result = BuildResult();
        var body = ScanMapper.ToBody(result);

        var back = ScanMapper.ToCore(body);

        Assert.Equal(DemoCanonical, back.Gs1.Canonical);
        Assert.Equal(ParseFidelity.Exact, back.Gs1.Fidelity);
        Assert.Equal("06921041411591", back.Udi.Di);
        Assert.Equal("B23100613", back.Udi.Lot);
        Assert.Equal("00226", back.Udi.Serial);
        Assert.Equal(new DateOnly(2028, 4, 18), back.Udi.ExpiryDate);
        Assert.Equal(result.RawHex, back.RawHex);
    }

    [Fact]
    public void Validator_AcceptsHealthyScan()
    {
        var body = ScanMapper.ToBody(BuildResult());
        var envelope = Envelope.Create(MessageTypes.Scan, body, "ph");

        Assert.Empty(ProtocolValidator.Validate(envelope));
    }

    [Fact]
    public void Validator_Rejects_WrongVersion_And_UnknownType()
    {
        var envelope = Envelope.Create(MessageTypes.Ping, new { }, "ph") with { V = 99 };
        Assert.Contains("unsupported-version:99", ProtocolValidator.Validate(envelope));

        var unknown = Envelope.Create("nope", new { }, "ph");
        Assert.Contains("unsupported-type:nope", ProtocolValidator.Validate(unknown));
    }

    [Fact]
    public void Validator_Rejects_OversizeAndMalformedScan()
    {
        var body = ScanMapper.ToBody(BuildResult()) with
        {
            Text = new string('A', ProtocolValidator.MaxTextLength + 1),
            RawHex = "XYZ",
        };

        var errors = ProtocolValidator.ValidateScan(body);

        Assert.Contains("text-too-long", errors);
        Assert.Contains("rawhex-not-hex", errors);

        var oversize = body with { RawHex = new string('A', ProtocolValidator.MaxRawHexLength + 2) };
        Assert.Contains("rawhex-too-long", ProtocolValidator.ValidateScan(oversize));
    }

    [Fact]
    public void ParseHex_AcceptsSpacedForm()
    {
        byte[] bytes = ScanMapper.ParseHex("30 31 1D");

        Assert.Equal(new byte[] { 0x30, 0x31, 0x1D }, bytes);
    }

    [Fact]
    public void Envelope_Create_SetsTimestamp()
    {
        var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var envelope = Envelope.Create(MessageTypes.Ping, new { }, "ph");
        var after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        Assert.InRange(envelope.Ts, before, after);
        Assert.Equal(ProtocolVersion.Current, envelope.V);
    }
}
