using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using VScan.Client;
using VScan.Core.Gs1;
using VScan.Core.Models;
using VScan.Core.Udi;
using VScan.Injection;
using VScan.Protocol;
using VScan.Server;

namespace VScan.Spike.Pipeline;

/// <summary>
/// S5 绔埌绔嚜妫€锛堟棤 UI 妗嗘灦锛夛細WinForms 鏂囨湰妗?+ ScanServer + ScanClient + KeyboardInjector銆?/// 娴嬮噺"鏋勯€犳壂鐮?鈫?缃戠粶寰€杩?鈫?娉ㄥ叆瀹屾垚 鈫?鍥炴墽"鐨勫叏绋嬫椂寤讹紝骞跺洖璇绘枃鏈鏍￠獙鍐呭銆?/// </summary>
internal static class Program
{
    private const string Frame = "0106921041411591112304191728041810B23100613\u001D2100226";
    private const int Scans = 100;

    [STAThread]
    private static int Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var textBox = new TextBox
        {
            Multiline = true,
            Dock = DockStyle.Fill,
            Font = new Font("Consolas", 11f),
            ScrollBars = ScrollBars.Vertical,
        };

        var form = new Form
        {
            Text = "VScan Pipeline Spike",
            Width = 900,
            Height = 300,
            StartPosition = FormStartPosition.CenterScreen,
        };
        form.Controls.Add(textBox);

        int exitCode = 5;
        var watchdog = new System.Windows.Forms.Timer { Interval = 60_000 };
        watchdog.Tick += (_, _) =>
        {
            Console.WriteLine("RESULT: TIMEOUT");
            form.Close();
        };

        form.Shown += async (_, _) =>
        {
            watchdog.Start();
            try
            {
                ForceForeground(form.Handle);
                textBox.Focus();
                await Task.Delay(400);

                var foreground = ForegroundWindow.GetCurrent();
                if (foreground is null || foreground.Handle != form.Handle)
                {
                    Console.WriteLine("RESULT: SKIPPED (鍓嶅彴涓嶆槸鑷绐楀彛)");
                    exitCode = 4;
                    return;
                }

                var injector = new KeyboardInjector();
                await using var server = new ScanServer(new ScanServerOptions
                {
                    Host = "127.0.0.1",
                    Port = 0,
                    PcId = "pc-spike",
                    PcName = "Pipeline Spike",
                    RequirePairing = false,
                });

                int handled = 0;
                server.ScanHandler = async (body, token) =>
                {
                    Interlocked.Increment(ref handled);
                    var core = ScanMapper.ToCore(body);
                    var result = await injector.TypeAsync(
                        core.Gs1.Canonical,
                        new InjectOptions { Terminator = KeyTerminator.Enter },
                        token);

                    return new ScanAckBody
                    {
                        ScanId = body.ScanId,
                        Result = result.Success ? AckResults.Injected : AckResults.Failed,
                        Text = core.Gs1.Canonical,
                        Error = result.Error,
                    };
                };

                await server.StartAsync();
                Console.WriteLine($"server on 127.0.0.1:{server.Port}");

                await using var client = new ScanClient(new ScanClientOptions
                {
                    ServerUri = new Uri($"ws://127.0.0.1:{server.Port}/ws"),
                    DeviceId = "ph-spike",
                    DeviceName = "Spike Phone",
                    AutoReconnect = false,
                });
                await client.ConnectAsync();
                Console.WriteLine("client connected");

                var latencies = new List<double>(Scans);
                var expected = new StringBuilder();

                for (int i = 0; i < Scans; i++)
                {
                    var body = BuildScan($"spike-{i}");
                    expected.Append(body.Gs1!.Canonical).Append("\r\n");

                    var started = Stopwatch.GetTimestamp();
                    var ack = await client.SendScanAsync(body);
                    var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

                    if (ack is null || ack.Result != AckResults.Injected)
                    {
                        Console.WriteLine($"scan {i} failed: {ack?.Result} {ack?.Error}");
                        exitCode = 2;
                        return;
                    }

                    latencies.Add(elapsed);
                    if (i == 0 || (i + 1) % 20 == 0)
                    {
                        Console.WriteLine($"scan {i + 1}: {elapsed:F1} ms");
                    }

                    await Task.Delay(10);
                }

                await Task.Delay(200);
                latencies.Sort();
                double p50 = latencies[latencies.Count / 2];
                double p95 = latencies[(int)Math.Ceiling(latencies.Count * 0.95) - 1];
                double max = latencies[^1];

                Console.WriteLine($"scans={Scans} handled={handled}");
                Console.WriteLine($"latency ms: p50={p50:F1} p95={p95:F1} max={max:F1}");

                string actual = textBox.Text ?? string.Empty;
                if (actual == expected.ToString())
                {
                    Console.WriteLine($"RESULT: PASS ({actual.Length} chars, {expected.Length} expected)");
                    exitCode = 0;
                }
                else
                {
                    Console.WriteLine($"RESULT: FAIL expected={expected.Length} actual={actual.Length}");
                    Console.WriteLine("actual=" + actual.Replace("\r", "\\r").Replace("\n", "\\n"));
                    exitCode = 1;
                }
            }
            catch (Exception exception)
            {
                Console.WriteLine("RESULT: ERROR " + exception);
                exitCode = 3;
            }
            finally
            {
                watchdog.Stop();
                form.Close();
            }
        };

        Application.Run(form);
        return exitCode;
    }

    private static ScanBody BuildScan(string scanId)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(Frame);
        var gs1 = Gs1Parser.Default.Parse(bytes);

        var result = new ScanResult
        {
            ScanId = scanId,
            Code = new ScanCode
            {
                Symbology = "DataMatrix",
                Engine = "spike",
                Text = Frame,
                RawBytes = bytes,
                Fnc1FirstPosition = true,
                CapturedAt = DateTimeOffset.Now,
            },
            Gs1 = gs1,
            Udi = UdiBuilder.Build(gs1),
            DeviceId = "ph-spike",
            ScannedAt = DateTimeOffset.Now,
        };

        return ScanMapper.ToBody(result);
    }

    private static void ForceForeground(nint hWnd)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            nint foreground = GetForegroundWindow();
            if (foreground == hWnd)
            {
                return;
            }

            uint foregroundThread = GetWindowThreadProcessId(foreground, out _);
            uint currentThread = GetCurrentThreadId();
            bool attached = foregroundThread != currentThread
                            && AttachThreadInput(currentThread, foregroundThread, true);

            try
            {
                BringWindowToTop(hWnd);
                SetForegroundWindow(hWnd);
                SetFocus(hWnd);
            }
            finally
            {
                if (attached)
                {
                    AttachThreadInput(currentThread, foregroundThread, false);
                }
            }

            Thread.Sleep(150);
        }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attachTo, uint attachFrom, bool attach);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(nint hWnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern nint SetFocus(nint hWnd);
}



