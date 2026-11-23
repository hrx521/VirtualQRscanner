using System.Text;
using VScan.Client;
using VScan.Core.Gs1;
using VScan.Core.Models;
using VScan.Core.Udi;
using VScan.Protocol;
using VScan.Server;

namespace VScan.Simulator;

/// <summary>
/// 模拟手机：连接 PC 端 WS 服务，按设定条数发送示例扫码结果并打印回执。
/// 用法：dotnet run --project src/VScan.Simulator -- --port 47100 --count 3
/// </summary>
internal static class Program
{
    private static readonly string[] Frames =
    [
        "0106921041411591112304191728041810B23100613\u001D2100226", // GS1 DataMatrix（带 GS）
        "010692104141159110B231006132100226",                       // 丢失 GS，走回溯推断
        "01069210414115911123041917280418",                         // 只有固定长度 AI
    ];

    private static int Main(string[] args)
    {
        int port = ReadInt(args, "--port", 47100);
        int count = ReadInt(args, "--count", 3);
        string host = ReadString(args, "--host", "127.0.0.1");
        bool selfHost = Array.IndexOf(args, "--self-host") >= 0;

        return RunAsync(host, port, count, selfHost).GetAwaiter().GetResult();
    }

    private static async Task<int> RunAsync(string host, int port, int count, bool selfHost)
    {
        ScanServer? server = null;

        if (selfHost)
        {
            server = new ScanServer(new ScanServerOptions
            {
                Host = "127.0.0.1",
                Port = port,
                PcId = "pc-sim",
                PcName = "Sim PC",
            });

            server.ScanHandler = (scan, _) => Task.FromResult(new ScanAckBody
            {
                ScanId = scan.ScanId,
                Result = AckResults.Injected,
                Text = scan.Text,
            });

            await server.StartAsync();
            port = server.Port;
            Console.WriteLine($"self-host server on 127.0.0.1:{port}");
        }

        try
        {
            return await RunClientAsync(host, port, count);
        }
        finally
        {
            if (server is not null)
            {
                await server.DisposeAsync();
            }
        }
    }

    private static async Task<int> RunClientAsync(string host, int port, int count)
    {
        var options = new ScanClientOptions
        {
            ServerUri = new Uri($"ws://{host}:{port}/ws"),
            DeviceId = "sim-" + Guid.NewGuid().ToString("N")[..6],
            DeviceName = "VScan Simulator",
            AutoReconnect = false,
        };

        await using var client = new ScanClient(options);
        client.HelloOkReceived += body => Console.WriteLine($"connected: session={body.SessionId} pc={body.PcName} proto={body.ProtoVersion}");

        try
        {
            await client.ConnectAsync();
        }
        catch (Exception exception)
        {
            Console.WriteLine($"connect failed: {exception.Message}");
            return 2;
        }

        int failures = 0;

        for (int i = 0; i < count; i++)
        {
            var body = BuildScanBody(Frames[i % Frames.Length]);
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var ack = await client.SendScanAsync(body);
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            if (ack is null)
            {
                failures++;
                Console.WriteLine($"[{i + 1}/{count}] ack=TIMEOUT");
                continue;
            }

            if (ack.Result == AckResults.Failed)
            {
                failures++;
            }

            Console.WriteLine(
                $"[{i + 1}/{count}] ack={ack.Result} rtt={elapsed:F0}ms server={ack.ElapsedMs}ms canonical={body.Gs1?.Canonical}");

            await Task.Delay(200);
        }

        Console.WriteLine(failures == 0 ? "SIMULATOR: PASS" : $"SIMULATOR: FAIL ({failures})");
        return failures == 0 ? 0 : 1;
    }

    private static ScanBody BuildScanBody(string frame)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(frame);
        var gs1 = Gs1Parser.Default.Parse(bytes);

        var result = new ScanResult
        {
            ScanId = MessageId.New(),
            Code = new ScanCode
            {
                Symbology = "DataMatrix",
                Engine = "simulator",
                Text = frame,
                RawBytes = bytes,
                Fnc1FirstPosition = frame.Contains('\u001D', StringComparison.Ordinal),
                DecodeMs = 35,
                CapturedAt = DateTimeOffset.Now,
            },
            Gs1 = gs1,
            Udi = UdiBuilder.Build(gs1),
            DeviceId = "sim",
            ScannedAt = DateTimeOffset.Now,
        };

        return ScanMapper.ToBody(result);
    }

    private static int ReadInt(string[] args, string name, int fallback)
        => int.TryParse(ReadString(args, name, string.Empty), out int value) ? value : fallback;

    private static string ReadString(string[] args, string name, string fallback)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
    }
}
