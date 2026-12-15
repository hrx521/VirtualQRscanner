using System.Text;
using VScan.Client;
using VScan.Core.Gs1;
using VScan.Core.Models;
using VScan.Core.Udi;
using VScan.Protocol;
using VScan.Server;

namespace VScan.Transport.Tests;

public class PairingTests
{
    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class MemoryPairingStore : IPairingStore
    {
        public List<PairedDevice> Devices { get; private set; } = [];

        public bool FailSave { get; init; }

        public int SaveCount { get; private set; }

        public IReadOnlyCollection<PairedDevice> Load() => Devices.ToArray();

        public void Save(IReadOnlyCollection<PairedDevice> devices)
        {
            SaveCount++;
            if (FailSave)
            {
                throw new IOException("disk-full");
            }

            Devices = [.. devices];
        }
    }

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
            DeviceId = "ph-pair",
            ScannedAt = DateTimeOffset.Now,
        });
    }

    [Fact]
    public void PairingService_CodeIsSixDigits_AndSingleUse()
    {
        var service = new PairingService();

        var token = service.CreateToken();

        Assert.Equal(6, token.Code.Length);
        Assert.True(token.Code.All(char.IsAsciiDigit));

        Assert.True(service.TryRedeem(token.Code, "dev-1", "Phone", out var device, out _));
        Assert.False(string.IsNullOrEmpty(device.DeviceToken));
        Assert.True(service.IsTrusted(device.DeviceToken));

        // 同一个码第二次兑换必须失败
        Assert.False(service.TryRedeem(token.Code, "dev-2", "Other", out _, out string reason));
        Assert.Equal("E003", reason);
    }

    [Fact]
    public void PairingService_ExpiredToken_IsRejected()
    {
        var clock = new FakeClock();
        var service = new PairingService(clock);
        var token = service.CreateToken();

        clock.Now = clock.Now.AddMinutes(6);

        Assert.False(service.TryRedeem(token.Code, "dev-1", "Phone", out _, out string reason));
        Assert.Equal("E003", reason);
    }

    [Fact]
    public void PairingService_RevokedToken_IsNotTrusted()
    {
        var service = new PairingService();
        var token = service.CreateToken();
        service.TryRedeem(token.Code, "dev-1", "Phone", out var device, out _);

        Assert.True(service.IsTrusted(device.DeviceToken));
        Assert.True(service.Revoke(device.DeviceToken));
        Assert.False(service.IsTrusted(device.DeviceToken));
    }

    [Fact]
    public void PairingService_PersistsTrustedDeviceAcrossInstances()
    {
        var store = new MemoryPairingStore();
        var first = new PairingService(store: store);
        var token = first.CreateToken();

        Assert.True(first.TryRedeem(token.Code, "dev-persist", "Phone", out var device, out _));
        Assert.Equal(1, store.SaveCount);

        var restarted = new PairingService(store: store);

        Assert.True(restarted.IsTrusted(device.DeviceToken));
        PairedDevice stored = Assert.Single(restarted.Devices);
        Assert.Equal("dev-persist", stored.DeviceId);
        Assert.Equal("Phone", stored.DeviceName);
    }

    [Fact]
    public void PairingService_PersistsRevocation()
    {
        var store = new MemoryPairingStore();
        var first = new PairingService(store: store);
        var token = first.CreateToken();
        Assert.True(first.TryRedeem(token.Code, "dev-revoke", "Phone", out var device, out _));

        Assert.True(first.Revoke(device.DeviceToken));

        var restarted = new PairingService(store: store);
        Assert.False(restarted.IsTrusted(device.DeviceToken));
        Assert.Empty(restarted.Devices);
    }

    [Fact]
    public void PairingService_StoreFailure_DoesNotBlockPairing()
    {
        var store = new MemoryPairingStore { FailSave = true };
        var service = new PairingService(store: store);
        Exception? failure = null;
        service.PersistenceFailed += exception => failure = exception;

        var token = service.CreateToken();

        Assert.True(service.TryRedeem(token.Code, "dev-store-fail", "Phone", out var device, out _));
        Assert.True(service.IsTrusted(device.DeviceToken));
        Assert.IsType<IOException>(failure);
    }

    [Fact(Timeout = 30_000)]
    public async Task Server_RequiresPairing_ThenAllowsScan()
    {
        await using var server = new ScanServer(new ScanServerOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            PcId = "pc-pair",
            PcName = "Pair PC",
            RequirePairing = true,
        });

        int handled = 0;
        server.ScanHandler = (scan, _) =>
        {
            Interlocked.Increment(ref handled);
            return Task.FromResult(new ScanAckBody
            {
                ScanId = scan.ScanId,
                Result = AckResults.Injected,
                Text = scan.Text,
            });
        };

        await server.StartAsync();

        var pairingRequired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var client = new ScanClient(new ScanClientOptions
        {
            ServerUri = new Uri($"ws://127.0.0.1:{server.Port}/ws"),
            DeviceId = "ph-pair",
            DeviceName = "Phone",
            AutoReconnect = false,
        });
        client.PairingRequired += () => pairingRequired.TrySetResult(true);

        await client.ConnectAsync();
        Assert.True(client.RequiresPairing);

        // 未配对发码 → 服务端回 E004，客户端返回 null 并触发事件
        var rejected = await client.SendScanAsync(MakeBody("scan-before-pair"));
        Assert.Null(rejected);
        Assert.True(await pairingRequired.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        // 兑换配对码
        var token = server.Pairing.CreateToken();
        Assert.True(await client.PairAsync(token.Code));

        // 配对后同一连接即可发码
        var ack = await client.SendScanAsync(MakeBody("scan-after-pair"));
        Assert.NotNull(ack);
        Assert.Equal(AckResults.Injected, ack!.Result);
        Assert.Equal(1, handled);
    }

    [Fact(Timeout = 30_000)]
    public async Task PairedToken_IsAcceptedAfterServerRestart_WithPersistentStore()
    {
        var store = new MemoryPairingStore();
        string deviceToken;

        await using (var firstServer = new ScanServer(new ScanServerOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            PcId = "pc-persist-1",
            PcName = "Persist PC 1",
            RequirePairing = true,
            Pairing = new PairingService(store: store),
        }))
        {
            await firstServer.StartAsync();
            var token = firstServer.Pairing.CreateToken();

            await using var first = new ScanClient(new ScanClientOptions
            {
                ServerUri = new Uri($"ws://127.0.0.1:{firstServer.Port}/ws"),
                DeviceId = "ph-restart",
                DeviceName = "Phone",
                AutoReconnect = false,
            });
            await first.ConnectAsync();
            Assert.True(await first.PairAsync(token.Code));
            deviceToken = firstServer.Pairing.Devices.Single().DeviceToken;
        }

        // 模拟 PC 应用重启：新的 ScanServer 只共享持久化 store，不共享内存对象。
        await using var restarted = new ScanServer(new ScanServerOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            PcId = "pc-persist-2",
            PcName = "Persist PC 2",
            RequirePairing = true,
            Pairing = new PairingService(store: store),
        });
        restarted.ScanHandler = (scan, _) => Task.FromResult(new ScanAckBody
        {
            ScanId = scan.ScanId,
            Result = AckResults.Injected,
        });
        await restarted.StartAsync();

        await using var second = new ScanClient(new ScanClientOptions
        {
            ServerUri = new Uri($"ws://127.0.0.1:{restarted.Port}/ws"),
            DeviceId = "ph-restart",
            DeviceName = "Phone",
            AutoReconnect = false,
            DeviceToken = deviceToken,
        });
        await second.ConnectAsync();
        Assert.False(second.RequiresPairing);

        var ack = await second.SendScanAsync(MakeBody("scan-after-restart"));
        Assert.NotNull(ack);
        Assert.Equal(AckResults.Injected, ack!.Result);
    }

    [Fact(Timeout = 30_000)]
    public async Task PairedToken_IsAcceptedOnNextConnection()
    {
        await using var server = new ScanServer(new ScanServerOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            PcId = "pc-pair2",
            PcName = "Pair PC 2",
            RequirePairing = true,
        });
        server.ScanHandler = (scan, _) => Task.FromResult(new ScanAckBody
        {
            ScanId = scan.ScanId,
            Result = AckResults.Injected,
        });
        await server.StartAsync();

        var token = server.Pairing.CreateToken();

        // 第一次连接：配对，拿到设备令牌
        string deviceToken;
        await using (var first = new ScanClient(new ScanClientOptions
        {
            ServerUri = new Uri($"ws://127.0.0.1:{server.Port}/ws"),
            DeviceId = "ph-remember",
            DeviceName = "Phone",
            AutoReconnect = false,
        }))
        {
            await first.ConnectAsync();
            Assert.True(await first.PairAsync(token.Code));
            deviceToken = server.Pairing.Devices.Single().DeviceToken;
        }

        // 第二次连接：带上设备令牌直接通过
        await using var second = new ScanClient(new ScanClientOptions
        {
            ServerUri = new Uri($"ws://127.0.0.1:{server.Port}/ws"),
            DeviceId = "ph-remember",
            DeviceName = "Phone",
            AutoReconnect = false,
            DeviceToken = deviceToken,
        });
        await second.ConnectAsync();
        Assert.False(second.RequiresPairing);

        var ack = await second.SendScanAsync(MakeBody("scan-reconnect"));
        Assert.NotNull(ack);
        Assert.Equal(AckResults.Injected, ack!.Result);
    }
}
