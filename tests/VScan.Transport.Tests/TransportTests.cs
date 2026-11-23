using System.Text;
using VScan.Client;
using VScan.Core.Gs1;
using VScan.Core.Models;
using VScan.Core.Udi;
using VScan.Protocol;
using VScan.Server;

namespace VScan.Transport.Tests;

public class TransportTests
{
    private const string Frame = "0106921041411591112304191728041810B23100613\u001D2100226";

    private static ScanBody MakeBody(string scanId)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(Frame);
        var gs1 = Gs1Parser.Default.Parse(bytes);

        var result = new ScanResult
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
            DeviceId = "ph-test",
            ScannedAt = DateTimeOffset.Now,
        };

        return ScanMapper.ToBody(result);
    }

    private static async Task<ScanServer> StartServerAsync(Func<ScanBody, CancellationToken, Task<ScanAckBody>> handler, Action onHandled)
    {
        var server = new ScanServer(new ScanServerOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            PcId = "pc-test",
            PcName = "Test PC",
        });

        server.ScanHandler = async (scan, token) =>
        {
            onHandled();
            return await handler(scan, token);
        };

        await server.StartAsync();
        return server;
    }

    [Fact(Timeout = 30_000)]
    public async Task Client_And_Server_RoundTrip_With_Dedupe()
    {
        int handled = 0;
        await using var server = await StartServerAsync(
            (scan, _) => Task.FromResult(new ScanAckBody
            {
                ScanId = scan.ScanId,
                Result = AckResults.Injected,
                Text = scan.Text,
            }),
            () => Interlocked.Increment(ref handled));

        Assert.True(server.Port > 0, "服务端未绑定到动态端口");

        await using var client = new ScanClient(new ScanClientOptions
        {
            ServerUri = new Uri($"ws://127.0.0.1:{server.Port}/ws"),
            DeviceId = "ph-test",
            DeviceName = "Phone",
            AutoReconnect = false,
        });

        await client.ConnectAsync();
        Assert.True(client.IsConnected);

        var body = MakeBody("scan-1");
        var ack = await client.SendScanAsync(body);

        Assert.NotNull(ack);
        Assert.Equal(AckResults.Injected, ack!.Result);
        Assert.Equal(1, handled);
        Assert.Equal(1, server.SessionCount);

        // 同一 ScanId 重复发送：命中服务端幂等缓存，不重复处理
        var duplicate = await client.SendScanAsync(body with { Offline = false });
        Assert.NotNull(duplicate);
        Assert.Equal(1, handled);
    }

    [Fact(Timeout = 30_000)]
    public async Task Client_Ping_ReturnsRoundTrip()
    {
        await using var server = await StartServerAsync(
            (scan, _) => Task.FromResult(new ScanAckBody { ScanId = scan.ScanId, Result = AckResults.Injected }),
            () => { });

        await using var client = new ScanClient(new ScanClientOptions
        {
            ServerUri = new Uri($"ws://127.0.0.1:{server.Port}/ws"),
            DeviceId = "ph-ping",
            DeviceName = "Phone",
            AutoReconnect = false,
        });

        await client.ConnectAsync();
        var rtt = await client.PingAsync();

        Assert.NotNull(rtt);
        Assert.True(rtt!.Value < TimeSpan.FromSeconds(3), $"RTT 过大：{rtt}");
    }

    [Fact]
    public async Task Client_WhenDisconnected_QueuesOffline()
    {
        await using var client = new ScanClient(new ScanClientOptions
        {
            ServerUri = new Uri("ws://127.0.0.1:9/ws"),
            DeviceId = "ph-offline",
            DeviceName = "Phone",
            AutoReconnect = false,
            ConnectTimeout = TimeSpan.FromMilliseconds(500),
        });

        var ack = await client.SendScanAsync(MakeBody("scan-offline-1"));

        Assert.Null(ack);
        Assert.Equal(1, client.OfflineCount);
    }

    [Fact(Timeout = 30_000)]
    public async Task Server_Rejects_MalformedPayload()
    {
        await using var server = await StartServerAsync(
            (scan, _) => Task.FromResult(new ScanAckBody { ScanId = scan.ScanId, Result = AckResults.Injected }),
            () => { });

        using var socket = new System.Net.WebSockets.ClientWebSocket();
        socket.Options.AddSubProtocol(ProtocolVersion.WebSocketSubProtocol);
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws"), CancellationToken.None);

        byte[] payload = Encoding.UTF8.GetBytes("{\"v\":1,\"type\":\"nope\",\"id\":\"x\",\"from\":\"ph\"}");
        await socket.SendAsync(payload, System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);

        var buffer = new byte[4096];
        var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
        string reply = Encoding.UTF8.GetString(buffer, 0, result.Count);

        Assert.Contains("\"error\"", reply);
        Assert.Contains("E007", reply);
    }
}
