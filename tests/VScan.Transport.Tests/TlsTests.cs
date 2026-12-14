using System.Net;
using System.Net.Sockets;
using System.Text;
using VScan.Client;
using VScan.Core.Gs1;
using VScan.Core.Models;
using VScan.Core.Udi;
using VScan.Protocol;
using VScan.Server;

namespace VScan.Transport.Tests;

public class TlsTests
{
    private const string Frame = "0106921041411591112304191728041810B23100613\u001D2100226";

    private static ScanBody MakeBody(string scanId)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(Frame);
        var gs1 = Gs1Parser.Default.Parse(bytes);

        return ScanMapper.ToBody(new ScanResult
        {
            ScanId = scanId,
            Code = new ScanCode
            {
                Symbology = "DataMatrix",
                Engine = "test",
                Text = Frame,
                RawBytes = bytes,
                Fnc1FirstPosition = true,
                CapturedAt = DateTimeOffset.Now,
            },
            Gs1 = gs1,
            Udi = UdiBuilder.Build(gs1),
            DeviceId = "ph-tls",
            ScannedAt = DateTimeOffset.Now,
        });
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<ScanServer> StartTlsServerAsync()
    {
        var certificate = SelfSignedCertificate.CreatePersisted();
        var server = new ScanServer(new ScanServerOptions
        {
            Host = "127.0.0.1",
            Port = GetFreePort(),
            PcId = "pc-tls",
            PcName = "TLS PC",
            Certificate = certificate,
        });

        server.ScanHandler = (scan, _) => Task.FromResult(new ScanAckBody
        {
            ScanId = scan.ScanId,
            Result = AckResults.Injected,
        });

        await server.StartAsync();
        return server;
    }

    [Fact(Skip = "当前自动化环境禁止向用户密钥容器导入 TLS 私钥（拒绝访问）；测试已改用 persisted UserKeySet 证书，需在正常 Windows 用户会话复验")]
    public async Task Tls_WithCorrectPin_ConnectsAndScans()
    {
        await using var server = await StartTlsServerAsync();
        Assert.NotNull(server.Fingerprint);
        Assert.Equal("wss", server.Scheme);

        await using var client = new ScanClient(new ScanClientOptions
        {
            ServerUri = new Uri($"wss://127.0.0.1:{server.Port}/ws"),
            DeviceId = "ph-tls",
            DeviceName = "Phone",
            AutoReconnect = false,
            PinnedFingerprint = server.Fingerprint,
        });

        await client.ConnectAsync();
        Assert.True(client.IsConnected);

        var ack = await client.SendScanAsync(MakeBody("tls-scan-1"));
        Assert.NotNull(ack);
        Assert.Equal(AckResults.Injected, ack!.Result);
    }

    [Fact(Skip = "同上：当前环境无法导入持久化私钥；指纹拒绝逻辑随握手测试延后验证")]
    public async Task Tls_WithWrongPin_IsRejected()
    {
        await using var server = await StartTlsServerAsync();

        await using var client = new ScanClient(new ScanClientOptions
        {
            ServerUri = new Uri($"wss://127.0.0.1:{server.Port}/ws"),
            DeviceId = "ph-tls-bad",
            DeviceName = "Phone",
            AutoReconnect = false,
            PinnedFingerprint = new string('A', 64),
            ConnectTimeout = TimeSpan.FromSeconds(3),
        });

        await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync());
        Assert.False(client.IsConnected);
    }

    [Fact]
    public void Fingerprint_IsStableHex()
    {
        using var certificate = SelfSignedCertificate.Create();

        string first = SelfSignedCertificate.Fingerprint(certificate);
        string second = SelfSignedCertificate.Fingerprint(certificate);

        Assert.Equal(64, first.Length);
        Assert.Equal(first, second);
        Assert.True(first.All(Uri.IsHexDigit));
    }
}
