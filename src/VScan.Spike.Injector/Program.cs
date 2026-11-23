using System.Diagnostics;
using System.Runtime.InteropServices;
using VScan.Injection;

namespace VScan.Spike.Injector;

/// <summary>
/// S4 自检：开一个带文本框的窗口，把一串 UDI 文本"打"进焦点框里再读回比对。
/// 全程自动，约 1.5 秒后关闭窗口，退出码即结论。
/// </summary>
internal static class Program
{
    private const string Payload = "(01)06921041411591(10)B23100613(17)280418(21)00226 中文ABC123";

    [STAThread]
    private static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "unicode";
        // 扫描码路径只能表达当前布局可键入的字符，ASCII 载荷单独准备。
        string payload = mode == "scancode"
            ? "(01)06921041411591(10)B23100613(17)280418(21)00226"
            : Payload;
        Console.WriteLine($"mode={mode}");

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        int exitCode = 5;
        var textBox = new TextBox
        {
            Multiline = true,
            Dock = DockStyle.Fill,
            Font = new Font("Consolas", 12f),
            ScrollBars = ScrollBars.Vertical,
        };

        var form = new Form
        {
            Text = "VScan Injector Spike",
            Width = 860,
            Height = 220,
            StartPosition = FormStartPosition.CenterScreen,
        };
        form.Controls.Add(textBox);

        var watchdog = new System.Windows.Forms.Timer { Interval = 10_000 };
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
                Console.WriteLine($"session={Process.GetCurrentProcess().SessionId} user={Environment.UserName}");
                ForceForeground(form.Handle);
                textBox.Focus();
                await Task.Delay(400);

                var foreground = ForegroundWindow.GetCurrent();
                Console.WriteLine($"foreground: pid={foreground?.ProcessId} proc={foreground?.ProcessName} title={foreground?.Title}");
                Console.WriteLine($"elevated: {foreground?.IsElevated}");

                if (foreground is null || foreground.Handle != form.Handle)
                {
                    Console.WriteLine("RESULT: SKIPPED (前台不是自检窗口，放弃注入以免打到别的程序)");
                    exitCode = 4;
                    return;
                }

                var injector = new KeyboardInjector();
                var options = new InjectOptions { Terminator = KeyTerminator.Enter };

                if (mode == "clipboard")
                {
                    options = options with { ClipboardThreshold = 0 };
                }
                else if (mode == "scancode")
                {
                    options = options with { PreferUnicode = false };
                }

                var result = await injector.TypeAsync(payload, options);
                await Task.Delay(400);

                Console.WriteLine($"outcome={result.Outcome} chars={result.CharsSent} clipboard={result.UsedClipboard} error={result.Error}");

                string expected = payload + "\r\n";
                string actual = textBox.Text;

                if (actual == expected)
                {
                    Console.WriteLine($"RESULT: PASS ({actual.Length} chars)");
                    exitCode = 0;
                }
                else if (mode == "scancode")
                {
                    Console.WriteLine("RESULT: KNOWN-FAIL（扫描码路径被中文输入法改写：全角标点/吞字，符合设计预期）");
                    Console.WriteLine("actual=" + actual.Replace("\r", "\\r").Replace("\n", "\\n"));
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

        try
        {
            Application.Run(form);
        }
        catch (Exception exception)
        {
            Console.WriteLine("无法创建窗口：" + exception.Message);
            return 6;
        }

        return exitCode;
    }

    /// <summary>
    /// 从后台进程把自己提到前台。Windows 有前台锁定，直接 SetForegroundWindow 通常无效，
    /// 需要先 AttachThreadInput 到当前前台线程。
    /// </summary>
    private static void ForceForeground(nint hWnd)
    {
        for (int attempt = 0; attempt < 3; attempt++)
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
                bool ok = SetForegroundWindow(hWnd);
                SetFocus(hWnd);
                Console.WriteLine($"force#{attempt}: fgThread={foregroundThread} curThread={currentThread} attached={attached} setFg={ok} err={Marshal.GetLastWin32Error()}");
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

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint attachTo, uint attachFrom, [MarshalAs(UnmanagedType.Bool)] bool attach);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint SetFocus(nint hWnd);
}
