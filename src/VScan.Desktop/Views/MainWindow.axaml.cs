using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using VScan.Desktop.Services;
using VScan.Server;

namespace VScan.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly ScanHostService _host;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private PairToken? _token;
    private bool _allowClose;

    /// <summary>设计时构造（Avalonia XAML 编译器要求无参构造函数）。</summary>
    public MainWindow() : this(new ScanHostService("designer", "designer"))
    {
    }

    public MainWindow(ScanHostService host)
    {
        _host = host;
        InitializeComponent();
        DataContext = _host;

        PauseCheck.IsCheckedChanged += (_, _) => _host.Paused = PauseCheck.IsChecked == true;
        TerminatorBox.SelectionChanged += (_, _) =>
        {
            _host.Terminator = TerminatorBox.SelectedIndex switch
            {
                1 => "Tab",
                2 => "None",
                _ => "Enter",
            };
        };

        _timer.Tick += (_, _) => RefreshStatus();
        _timer.Start();

        Closing += (_, args) =>
        {
            if (!_allowClose)
            {
                args.Cancel = true;
                Hide();
            }
        };
    }

    public void PrepareExit()
    {
        _allowClose = true;
        _timer.Stop();
    }

    public void OnHostStarted(ScanHostService host)
    {
        StatusText.Text = $"服务运行中 · WS 端口 {host.Server.Port} · UDP 发现 {host.Server.Port + 1}";
        RefreshToken();
        RefreshStatus();
    }

    public void OnHostFailed(Exception exception)
    {
        StatusText.Text = "启动失败：" + exception.Message;
    }

    private void OnNewPairClick(object? sender, RoutedEventArgs e)
    {
        RefreshToken();
    }

    private void RefreshToken()
    {
        _token = _host.CreatePairingToken();
        PairingCodeText.Text = _token.Code;
        PairingHintText.Text = $"有效期至 {_token.ExpiresAt.ToLocalTime():HH:mm:ss}";
    }

    private void RefreshStatus()
    {
        if (_token is not null && _token.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            _token = null;
            PairingCodeText.Text = "------";
            PairingHintText.Text = "配对码已过期，点击生成新配对码";
        }

        var sessions = _host.Sessions;
        DevicesText.Text = sessions.Count == 0
            ? "未连接设备"
            : string.Join(" · ", sessions.Select(s =>
                $"{s.DeviceName}{(s.IsPaired ? string.Empty : "(未配对)")}"));

        if (_host.Server.Port > 0)
        {
            StatusText.Text = $"服务运行中 · WS 端口 {_host.Server.Port} · 已连接 {sessions.Count} 台设备";
        }
    }
}
