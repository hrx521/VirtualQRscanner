using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using VScan.Phone.Models;
using VScan.Phone.Services;

namespace VScan.Phone.Views;

public partial class MainView : UserControl
{
    private readonly PhoneSession _session;
    private readonly DispatcherTimer _timer;
    private bool _subscribed;

    public MainView()
        : this(PhoneServices.Session)
    {
    }

    public MainView(PhoneSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        InitializeComponent();

        HostBox.Text = _session.Host;
        PortBox.Text = _session.Port.ToString(CultureInfo.InvariantCulture);
        ContinuousCheck.IsChecked = _session.ContinuousScan;
        DeviceText.Text = $"本机：{_session.DeviceName} · {ShortId(_session.DeviceId)}";

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => RefreshState();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnConnectClicked(object? sender, RoutedEventArgs e)
    {
        if (_session.IsConnected)
        {
            await _session.DisconnectAsync();
            RefreshState();
            return;
        }

        string host = HostBox.Text?.Trim() ?? string.Empty;
        if (!int.TryParse(PortBox.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port))
        {
            StatusText.Text = "端口必须是数字";
            return;
        }

        await _session.ConnectAsync(host, port);
        RefreshState();
    }

    private async void OnPairClicked(object? sender, RoutedEventArgs e)
    {
        string code = PairCodeBox.Text?.Trim() ?? string.Empty;
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            StatusText.Text = "配对码是 6 位数字";
            return;
        }

        await _session.PairAsync(code);
        RefreshState();
    }

    private void OnScanClicked(object? sender, RoutedEventArgs e)
    {
        if (!_session.CanScan)
        {
            StatusText.Text = "请先连接 PC 并完成配对";
            return;
        }

        bool continuous = ContinuousCheck.IsChecked == true;
        _session.ContinuousScan = continuous;
        PhoneServices.RequestScan?.Invoke(continuous);
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            _session.StateChanged += OnStateChanged;
            _session.HistoryChanged += OnHistoryChanged;
            _subscribed = true;
        }

        _timer.Start();
        RefreshState();
        RefreshHistory();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            _session.StateChanged -= OnStateChanged;
            _session.HistoryChanged -= OnHistoryChanged;
            _subscribed = false;
        }

        _timer.Stop();
    }

    private void OnStateChanged() =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_subscribed)
            {
                RefreshState();
            }
        });

    private void OnHistoryChanged() =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_subscribed)
            {
                RefreshHistory();
            }
        });

    private void RefreshState()
    {
        StatusText.Text = _session.Status;
        ConnectButton.Content = _session.IsConnected ? "断开" : "连接";
        PairButton.IsEnabled = _session.IsConnected;
        PairButton.Content = _session.IsAuthorized ? "重新配对" : "配对";
        ScanButton.IsEnabled = _session.CanScan;
        ScanHint.Text = _session.CanScan
            ? "点击扫码，结果自动发送到 PC 当前前台输入框。"
            : "连接 PC 并完成配对后可以扫码；结果自动发送到 PC 当前前台输入框。";
    }

    private void RefreshHistory()
    {
        IReadOnlyList<PhoneHistoryItem> history = _session.GetHistory();
        HistoryItems.ItemsSource = history.Take(50).ToList();
        EmptyHistoryText.IsVisible = history.Count == 0;
    }

    private static string ShortId(string id) => id.Length <= 8 ? id : id[..8];
}
