using System.Security.Cryptography.X509Certificates;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using VScan.Desktop.Services;
using VScan.Desktop.Views;

namespace VScan.Desktop;

public partial class App : Application
{
    private ScanHostService? _host;
    private X509Certificate2? _tlsCertificate;
    private TrayIcon? _tray;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            X509Certificate2? tlsCertificate = null;
            string? tlsWarning = null;
            try
            {
                tlsCertificate = new DesktopTlsCertificateStore().LoadOrCreate();
            }
            catch (Exception exception)
            {
                // SChannel 需要可用的用户密钥容器；失败时继续明文模式，但必须在 UI 明确警告。
                tlsWarning = "TLS 未启用：" + exception.Message;
            }

            _tlsCertificate = tlsCertificate;

            var settingsStore = new DesktopSettingsStore();
            DesktopSettings settings = settingsStore.LoadOrCreate();
            _host = new ScanHostService(
                pcId: "pc-" + Guid.NewGuid().ToString("N")[..6],
                pcName: Environment.MachineName,
                pairingStore: new DpapiPairingStore(),
                historyStore: new JsonHistoryStore(),
                tlsCertificate: tlsCertificate)
            {
                InjectNonUdi = settings.InjectNonUdi,
                NonUdiTextStrategy = settings.NonUdiTextStrategy,
                SettingsStore = settingsStore,
            };

            var window = new MainWindow(_host);
            if (tlsWarning is not null)
            {
                window.OnTlsUnavailable(tlsWarning);
            }

            desktop.MainWindow = window;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _tray = new TrayIcon
            {
                Icon = LoadIcon(),
                ToolTipText = "VScan 虚拟扫码枪",
                Menu = BuildTrayMenu(desktop, window),
            };
            _tray.Clicked += (_, _) => ShowWindow(window);

            TrayIcon.SetIcons(this, new TrayIcons { _tray });

            desktop.Exit += (_, _) =>
            {
                _tray?.Dispose();
                _host?.DisposeAsync().AsTask().GetAwaiter().GetResult();
                _tlsCertificate?.Dispose();
                _tlsCertificate = null;
            };

            _ = StartHostAsync(window);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task StartHostAsync(MainWindow window)
    {
        try
        {
            await _host!.StartAsync();
            window.OnHostStarted(_host);
        }
        catch (Exception exception)
        {
            window.OnHostFailed(exception);
        }
    }

    private static NativeMenu BuildTrayMenu(
        IClassicDesktopStyleApplicationLifetime desktop,
        Window window)
    {
        var show = new NativeMenuItem("显示主窗口");
        show.Click += (_, _) => ShowWindow(window);

        var exit = new NativeMenuItem("退出");
        exit.Click += (_, _) =>
        {
            (window as MainWindow)?.PrepareExit();
            desktop.Shutdown();
        };

        var menu = new NativeMenu();
        menu.Items.Add(show);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exit);
        return menu;
    }

    private static void ShowWindow(Window window)
    {
        window.Show();
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
    }

    private static WindowIcon? LoadIcon()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://VScan/Assets/vscan.ico"));
            return new WindowIcon(stream);
        }
        catch
        {
            return null;
        }
    }
}
