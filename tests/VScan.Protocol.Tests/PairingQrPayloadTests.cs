using VScan.Protocol;

namespace VScan.Protocol.Tests;

public class PairingQrPayloadTests
{
    [Fact]
    public void ToUri_ThenTryParse_RoundTrips()
    {
        var payload = new PairingQrPayload("192.168.3.20", 47100, "123456", "PC & Lab", "ABCDEF");

        string uri = payload.ToUri();

        Assert.StartsWith("vscan://pair?v=1&", uri);
        Assert.Contains("name=PC%20%26%20Lab", uri);
        Assert.True(PairingQrPayload.TryParse(uri, out PairingQrPayload parsed));
        Assert.Equal(payload, parsed);
    }

    [Fact]
    public void TryParse_MissingOptionalFields_UsesEmptyNameAndNullFingerprint()
    {
        const string uri = "vscan://pair?v=1&host=pc.local&port=47100&code=000007";

        Assert.True(PairingQrPayload.TryParse("  " + uri + "  ", out PairingQrPayload parsed));
        Assert.Equal("pc.local", parsed.Host);
        Assert.Equal(47100, parsed.Port);
        Assert.Equal("000007", parsed.Code);
        Assert.Equal(string.Empty, parsed.PcName);
        Assert.Null(parsed.Fingerprint);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a pairing code")]
    [InlineData("https://pair?v=1&host=192.168.1.2&port=47100&code=123456")]
    [InlineData("vscan://other?v=1&host=192.168.1.2&port=47100&code=123456")]
    [InlineData("vscan://pair?host=192.168.1.2&port=47100&code=123456")]
    [InlineData("vscan://pair?v=2&host=192.168.1.2&port=47100&code=123456")]
    [InlineData("vscan://pair?v=1&port=47100&code=123456")]
    [InlineData("vscan://pair?v=1&host=bad%20host&port=47100&code=123456")]
    [InlineData("vscan://pair?v=1&host=192.168.1.2&port=0&code=123456")]
    [InlineData("vscan://pair?v=1&host=192.168.1.2&port=70000&code=123456")]
    [InlineData("vscan://pair?v=1&host=192.168.1.2&port=abc&code=123456")]
    [InlineData("vscan://pair?v=1&host=192.168.1.2&port=47100")]
    [InlineData("vscan://pair?v=1&host=192.168.1.2&port=47100&code=12345")]
    [InlineData("vscan://pair?v=1&host=192.168.1.2&port=47100&code=12345a")]
    public void TryParse_InvalidPayload_ReturnsFalse(string? text)
    {
        Assert.False(PairingQrPayload.TryParse(text, out _));
    }
}
