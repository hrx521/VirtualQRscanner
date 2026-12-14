using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using VScan.Client;
using VScan.Phone.Models;
using VScan.Phone.Services;
using VScan.Protocol;

namespace VScan.Phone.Views;

public partial class MainView : UserControl
{
    private readonly PhoneSession _session;
    private readonly DispatcherTimer _timer;
    private bool _subscribed;
    private bool _discovering;
    private string? _localStatus;
    private DateTime _localStatusUntil;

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
        FingerprintBox.Text = _session.Fingerprint;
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
            SetLocalStatus("端口必须是数字");
            return;
        }

        await _session.ConnectAsync(host, port, FingerprintBox.Text);
        RefreshState();
    }

    private async void OnPairClicked(object? sender, RoutedEventArgs e)
    {
        string code = PairCodeBox.Text?.Trim() ?? string.Empty;
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            SetLocalStatus("配对码是 6 位数字");
            return;
        }

        await _session.PairAsync(code);
        RefreshState();
    }

    private void OnScanClicked(object? sender, RoutedEventArgs e)
    {
        if (!_session.CanScan)
        {
            SetLocalStatus("请先连接 PC 并完成配对");
            return;
        }

        bool continuous = ContinuousCheck.IsChecked == true;
        _session.ContinuousScan = continuous;
        PhoneServices.RequestScan?.Invoke(continuous);
    }

    private void OnPairingScanClicked(object? sender, RoutedEventArgs e)
    {
        if (PhoneServices.RequestPairingScan is null)
        {
            SetLocalStatus("当前无法打开相机");
            return;
        }

        SetLocalStatus("请扫描 PC 上的配对二维码…");
        PhoneServices.RequestPairingScan();
    }

    private async void OnDiscoverClicked(object? sender, RoutedEventArgs e)
    {
        if (_discovering)
        {
            return;
        }

        _discovering = true;
        DiscoverButton.IsEnabled = false;
        SetLocalStatus("正在搜索局域网 PC…", 4);

        try
        {
            IReadOnlyList<DiscoveredPc> found = await PhoneDiscovery.DiscoverAsync(TimeSpan.FromSeconds(2));
            if (found.Count == 0)
            {
                SetLocalStatus("未发现 PC：确认手机与 PC 在同一 Wi-Fi，且 PC 已启动 VScan 服务", 6);
                return;
            }

            DiscoveredPc first = found[0];
            HostBox.Text = first.Address.ToString();
            PortBox.Text = (first.Info.Port > 0 ? first.Info.Port : 47100).ToString(CultureInfo.InvariantCulture);
            FingerprintBox.Text = first.Info.Fp ?? string.Empty;
            string names = string.Join(
                "、",
                found.Take(3).Select(item => $"{item.Info.Name} ({item.Address})"));
            string more = found.Count > 3 ? $" 等 {found.Count} 台" : string.Empty;
            SetLocalStatus($"发现 {found.Count} 台：{names}{more}；已填入第一台", 6);
        }
        catch (Exception exception)
        {
            SetLocalStatus("搜索失败：" + exception.Message, 6);
        }
        finally
        {
            _discovering = false;
            DiscoverButton.IsEnabled = true;
        }
    }

    private void OnPairingQrScanned(string uri) =>
        Dispatcher.UIThread.Post(HandlePendingPairingUri);

    private async void HandlePendingPairingUri()
    {
        string? uri = PhoneServices.ConsumePendingPairingUri();
        if (uri is null)
        {
            return;
        }

        if (!PairingQrPayload.TryParse(uri, out PairingQrPayload payload))
        {
            SetLocalStatus("扫描到的不是 VScan 配对二维码");
            return;
        }

        HostBox.Text = payload.Host;
        PortBox.Text = payload.Port.ToString(CultureInfo.InvariantCulture);
        PairCodeBox.Text = payload.Code;
        FingerprintBox.Text = payload.Fingerprint ?? string.Empty;

        string payloadFingerprint = payload.Fingerprint?.Trim().ToUpperInvariant() ?? string.Empty;
        bool sameTarget = _session.IsConnected
            && string.Equals(_session.Host, payload.Host, StringComparison.OrdinalIgnoreCase)
            && _session.Port == payload.Port
            && string.Equals(_session.Fingerprint, payloadFingerprint, StringComparison.OrdinalIgnoreCase);

        if (!sameTarget)
        {
            await _session.ConnectAsync(payload.Host, payload.Port, payload.Fingerprint);
        }

        if (!_session.IsConnected)
        {
            RefreshState();
            return;
        }

        if (!_session.IsAuthorized)
        {
            await _session.PairAsync(payload.Code);
        }

        if (_session.IsAuthorized)
        {
            PairCodeBox.Text = string.Empty;
        }

        RefreshState();
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            _session.StateChanged += OnStateChanged;
            _session.HistoryChanged += OnHistoryChanged;
            PhoneServices.PairingQrScanned += OnPairingQrScanned;
            _subscribed = true;
        }

        _timer.Start();
        RefreshState();
        RefreshHistory();
        HandlePendingPairingUri();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            _session.StateChanged -= OnStateChanged;
            _session.HistoryChanged -= OnHistoryChanged;
            PhoneServices.PairingQrScanned -= OnPairingQrScanned;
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

    private void SetLocalStatus(string text, int seconds = 4)
    {
        _localStatus = text;
        _localStatusUntil = DateTime.UtcNow.AddSeconds(seconds);
        StatusText.Text = text;
    }

    private void RefreshState()
    {
        if (_localStatus is not null && DateTime.UtcNow < _localStatusUntil)
        {
            StatusText.Text = _localStatus;
        }
        else
        {
            _localStatus = null;
            StatusText.Text = _session.Status;
        }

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
