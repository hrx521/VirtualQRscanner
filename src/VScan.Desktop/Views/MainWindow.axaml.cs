using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using VScan.Desktop.Models;
using VScan.Desktop.Services;
using VScan.Protocol;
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

        // 新扫码总是在索引 0 插入；若继续保留旧选中项，它会在列表里越滑越靠下。
        _host.History.CollectionChanged += OnHistoryCollectionChanged;

        PauseCheck.IsCheckedChanged += (_, _) => _host.Paused = PauseCheck.IsChecked == true;
        InjectNonUdiCheck.IsChecked = _host.InjectNonUdi;
        InjectNonUdiCheck.IsCheckedChanged += (_, _) =>
        {
            _host.InjectNonUdi = InjectNonUdiCheck.IsChecked == true;
            _host.SaveSettings();
        };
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
        string scheme = host.Server.Scheme == "wss" ? "WSS" : "WS";
        StatusText.Text = $"服务运行中 · {scheme} 端口 {host.Server.Port} · UDP 发现 {host.Server.Port + 1}";
        RefreshToken();
        RefreshStatus();
    }

    public void OnHostFailed(Exception exception)
    {
        StatusText.Text = "启动失败：" + exception.Message;
    }

    public void OnTlsUnavailable(string message)
    {
        TlsWarningText.Text = message;
        TlsWarningText.IsVisible = true;
    }

    private void OnNewPairClick(object? sender, RoutedEventArgs e)
    {
        RefreshToken();
    }

    private void OnHistoryCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || e.NewStartingIndex != 0)
        {
            return;
        }

        // 等 ListBox 处理完本次集合变更并完成布局后再选中/滚到最新行。
        Dispatcher.UIThread.Post(SelectNewestHistory, DispatcherPriority.Background);
    }

    private void SelectNewestHistory()
    {
        if (_host.History.Count == 0)
        {
            return;
        }

        ScanHistoryItem newest = _host.History[0];
        HistoryList.SelectedItem = newest;
        HistoryList.ScrollIntoView(newest);
    }

    private async void OnCopyHistoryClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not ScanHistoryItem item
            || string.IsNullOrEmpty(item.Canonical))
        {
            return;
        }

        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(item.Canonical);
            }
        }
        catch (Exception exception)
        {
            StatusText.Text = "复制失败：" + exception.Message;
        }
    }

    private void OnDeleteHistoryClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not ScanHistoryItem item)
        {
            return;
        }

        if (_host.RemoveHistory(item))
        {
            RefreshStatus();
        }
    }

    private void OnClearAllHistoryClicked(object? sender, RoutedEventArgs e)
    {
        _host.ClearHistory();
        RefreshStatus();
    }

    private void RefreshToken()
    {
        _token = _host.CreatePairingToken();
        PairingCodeText.Text = _token.Code;
        UpdatePairingQr();
    }

    private void UpdatePairingQr()
    {
        if (_token is null)
        {
            PairingCodeText.Text = "------";
            PairingHintText.Text = "配对码已过期，点击生成新配对码";
            PairingQrImage.Source = null;
            PairingQrImage.IsVisible = false;
            PairingQrHint.Text = "配对码已过期";
            return;
        }

        string expiry = $"有效期至 {_token.ExpiresAt.ToLocalTime():HH:mm:ss}";
        string? host = LanAddressResolver.GetPrimaryIPv4();
        int port = _host.Server.Port;

        if (host is null || port <= 0)
        {
            PairingHintText.Text = $"{expiry} · 未找到局域网 IPv4，请检查网络或手动输入 6 位码";
            PairingQrImage.Source = null;
            PairingQrImage.IsVisible = false;
            PairingQrHint.Text = "未找到局域网 IP";
            return;
        }

        try
        {
            string? fingerprint = _host.Server.Fingerprint;
            var payload = new PairingQrPayload(host, port, _token.Code, Environment.MachineName, fingerprint);
            PairingQrImage.Source = QrCodeRenderer.Render(payload.ToUri());
            PairingQrImage.IsVisible = true;
            PairingQrHint.Text = fingerprint is null ? "手机扫此码配对（未加密）" : "手机扫此码配对（TLS）";
            PairingHintText.Text = $"{expiry} · {host}:{port}";
        }
        catch (Exception exception)
        {
            PairingQrImage.Source = null;
            PairingQrImage.IsVisible = false;
            PairingQrHint.Text = "二维码生成失败";
            PairingHintText.Text = $"{expiry} · {host}:{port} · {exception.Message}";
        }
    }

    private void RefreshStatus()
    {
        if (_token is not null && _token.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            _token = null;
            UpdatePairingQr();
        }

        var sessions = _host.Sessions;
        DevicesText.Text = sessions.Count == 0
            ? "未连接设备"
            : string.Join(" · ", sessions.Select(s =>
                $"{s.DeviceName}{(s.IsPaired ? string.Empty : "(未配对)")}"));

        if (_host.Server.Port > 0)
        {
            string scheme = _host.Server.Scheme == "wss" ? "WSS" : "WS";
            StatusText.Text = $"服务运行中 · {scheme} 端口 {_host.Server.Port} · 已连接 {sessions.Count} 台设备";
        }

        HistoryCountText.Text = $"共 {_host.History.Count} 条";
        ClearAllHistoryButton.IsEnabled = _host.History.Count > 0;
    }
}
