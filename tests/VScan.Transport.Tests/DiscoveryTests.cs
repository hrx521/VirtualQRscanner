using System.Net;
using System.Net.Sockets;
using VScan.Client;
using VScan.Protocol;
using VScan.Server;

namespace VScan.Transport.Tests;

public class DiscoveryTests
{
    private static int GetFreeUdpPort()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    [Fact]
    public void Discovery_EncodeParse_RoundTrips()
    {
        byte[] who = DiscoveryProtocol.EncodeWho();
        Assert.NotNull(DiscoveryProtocol.ParseWho(who));

        byte[] info = DiscoveryProtocol.EncodeInfo(new DiscoveryInfo
        {
            PcId = "pc-1",
            Name = "PC 1",
            Port = 47100,
            Fp = "ABC",
            Pairing = true,
        });

        var parsed = DiscoveryProtocol.ParseInfo(info);

        Assert.NotNull(parsed);
        Assert.Equal("pc-1", parsed!.PcId);
        Assert.Equal(47100, parsed.Port);
        Assert.Equal("ABC", parsed.Fp);
        Assert.True(parsed.Pairing);
    }

    [Fact]
    public void Discovery_UnknownPayload_ReturnsNull()
    {
        Assert.Null(DiscoveryProtocol.ParseWho("not json"u8));
        Assert.Null(DiscoveryProtocol.ParseInfo("{\"t\":\"vscan.who\"}"u8));
    }

    [Fact(Timeout = 30_000)]
    public async Task DiscoveryClient_FindsServer_PairingFlagAndPort()
    {
        int udpPort = GetFreeUdpPort();

        await using var server = new ScanServer(new ScanServerOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            PcId = "pc-disc",
            PcName = "Discovery PC",
            RequirePairing = true,
            DiscoveryPort = udpPort,
        });

        await server.StartAsync();

        var found = await DiscoveryClient.DiscoverAsync(TimeSpan.FromMilliseconds(800), udpPort);

        Assert.Contains(found, info =>
            info.PcId == "pc-disc"
            && info.Name == "Discovery PC"
            && info.Port == server.Port
            && info.Pairing);
    }
}
