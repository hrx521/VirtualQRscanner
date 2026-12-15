using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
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
    private bool _historySnapshotReady;
    private string? _lastHistoryScanId;
    private string? _localStatus;
    private DateTime _localStatusUntil;
    private TopLevel? _topLevel;
    private PhoneHistoryItem? _detailItem;
    private IPointer? _swipePointer;
    private Point _swipeStart;
    private bool _swipeFromLeft;
    private bool _swipeTracking;
    private DateTime _lastEdgeSwipeCloseAt;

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
        SendToPcCheck.IsChecked = _session.SendToPc;
        SendToPcCheck.IsCheckedChanged += (_, _) => OnSendToPcChanged();
        DeviceText.Text = $"本机：{_session.DeviceName} · {ShortId(_session.DeviceId)}";

        // 根级隧道监听，使“从屏幕边缘向内滑”不被详情内容或滚动条吞掉。
        AddHandler(InputElement.PointerPressedEvent, OnRootPointerPressed, RoutingStrategies.Tunnel, true);
        AddHandler(InputElement.PointerMovedEvent, OnRootPointerMoved, RoutingStrategies.Tunnel, true);
        AddHandler(InputElement.PointerReleasedEvent, OnRootPointerReleased, RoutingStrategies.Tunnel, true);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => RefreshState();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ApplySendModeVisibility();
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

    private void OnSendToPcChanged()
    {
        _localStatus = null;
        _session.SendToPc = SendToPcCheck.IsChecked == true;
        if (_session.SendToPc && !_session.CanScan)
        {
            SetLocalStatus("扫码时自动发送到PC端已开启：请先连接 PC 并完成配对", 6);
        }

        ApplySendModeVisibility();
        RefreshState();
    }

    private void OnHistoryDetailsClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PhoneHistoryItem item)
        {
            ShowDetail(item);
        }
    }

    private async void OnHistoryCopyClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PhoneHistoryItem item)
        {
            await CopyTextAsync(item.CopyText);
        }
    }

    private void OnHistoryDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PhoneHistoryItem item)
        {
            _session.RemoveHistory(item.ScanId);
        }
    }

    private void OnClearAllHistoryClicked(object? sender, RoutedEventArgs e)
    {
        _session.ClearHistory();
    }

    private void OnCloseDetailClicked(object? sender, RoutedEventArgs e)
    {
        CloseDetail();
    }

    private async void OnDetailCopyClicked(object? sender, RoutedEventArgs e)
    {
        if (_detailItem is not null)
        {
            await CopyTextAsync(_detailItem.CopyText);
        }
    }

    private void OnDetailDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (_detailItem is null)
        {
            return;
        }

        if (_session.RemoveHistory(_detailItem.ScanId))
        {
            CloseDetail();
        }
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

        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            _topLevel.BackRequested += OnBackRequested;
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

        if (_topLevel is not null)
        {
            _topLevel.BackRequested -= OnBackRequested;
            _topLevel = null;
        }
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
        SendModeHint.Text = _session.SendToPc
            ? "开启后需要连接 PC 并完成配对，扫码结果自动发送并注入当前前台窗口。"
            : "关闭时仅在本机扫码、解析并记录，解析结果在下方列表显示。";
        ScanHint.Text = !_session.SendToPc
            ? "当前仅本机：扫码结果在本机解析展示并记录，不发送到 PC。"
            : _session.CanScan
                ? "点击扫码，结果自动发送到 PC 当前前台输入框。"
                : "扫码时自动发送到PC端已开启：请先连接 PC 并完成配对，然后才能扫码。";
    }

    private void ApplySendModeVisibility()
    {
        ConnectionCard.IsVisible = _session.SendToPc;
        ParsedResultCard.IsVisible = !_session.SendToPc;
    }

    private void RefreshHistory()
    {
        IReadOnlyList<PhoneHistoryItem> history = _session.GetHistory();
        PhoneHistoryItem? latest = history.Count > 0 ? history[0] : null;
        bool newScan = latest is not null && !string.Equals(latest.ScanId, _lastHistoryScanId, StringComparison.Ordinal);
        HistoryItems.ItemsSource = history.Take(50).ToList();
        ParsedListBox.ItemsSource = history;
        ParsedListBox.SelectedIndex = -1;
        ParsedCountText.Text = $"{history.Count} 条";
        ParsedEmptyText.IsVisible = history.Count == 0;
        EmptyHistoryText.IsVisible = history.Count == 0;
        ClearAllHistoryButton.IsEnabled = history.Count > 0;

        if (_historySnapshotReady
            && newScan
            && !_session.SendToPc
            && !_session.ContinuousScan)
        {
            ShowDetail(latest!);
        }

        _lastHistoryScanId = latest?.ScanId;
        _historySnapshotReady = true;
    }

    private void ShowDetail(PhoneHistoryItem item)
    {
        _detailItem = item;
        DetailTitle.Text = item.Title;
        DetailText.Text = BuildDetailText(item);
        DetailOverlay.IsVisible = true;
    }

    private void CloseDetail()
    {
        DetailOverlay.IsVisible = false;
        _detailItem = null;
        _swipeTracking = false;
        _swipePointer = null;
    }

    private async Task CopyTextAsync(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
            }
        }
        catch (Exception exception)
        {
            SetLocalStatus("复制失败：" + exception.Message, 6);
        }
    }

    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (DetailOverlay.IsVisible)
        {
            CloseDetail();
            e.Handled = true;
            return;
        }

        // 某些 Android 实现会在应用侧滑关闭后仍补发一次系统返回，避免把 Activity 一起关掉。
        if (DateTime.UtcNow - _lastEdgeSwipeCloseAt < TimeSpan.FromMilliseconds(700))
        {
            e.Handled = true;
        }
    }

    private void OnRootPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _swipeTracking = false;
        if (!DetailOverlay.IsVisible)
        {
            return;
        }

        Point position = e.GetPosition(this);
        const double edgeWidth = 24;
        bool fromLeft = position.X <= edgeWidth;
        bool fromRight = position.X >= Bounds.Width - edgeWidth;
        if (!fromLeft && !fromRight)
        {
            return;
        }

        _swipeTracking = true;
        _swipeFromLeft = fromLeft;
        _swipeStart = position;
        _swipePointer = e.Pointer;
    }

    private void OnRootPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_swipeTracking || !DetailOverlay.IsVisible || !ReferenceEquals(e.Pointer, _swipePointer))
        {
            return;
        }

        Point position = e.GetPosition(this);
        double dx = position.X - _swipeStart.X;
        double dy = position.Y - _swipeStart.Y;
        bool inward = _swipeFromLeft ? dx > 0 : dx < 0;
        if (inward && Math.Abs(dx) >= 64 && Math.Abs(dx) > Math.Abs(dy) * 1.5)
        {
            _swipeTracking = false;
            _swipePointer = null;
            _lastEdgeSwipeCloseAt = DateTime.UtcNow;
            CloseDetail();
            e.Handled = true;
        }
    }

    private void OnRootPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (ReferenceEquals(e.Pointer, _swipePointer))
        {
            _swipeTracking = false;
            _swipePointer = null;
        }
    }

    private static string BuildDetailText(PhoneHistoryItem item)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"摘要：{item.Detail}");
        builder.AppendLine($"保真度：{item.Fidelity}");
        builder.AppendLine($"发送/记录状态：{item.AckText}");
        builder.AppendLine();

        ScanBody? body = item.Body;
        if (body is null)
        {
            builder.AppendLine("此记录由旧版本保存，未包含完整解析数据。");
            return builder.ToString();
        }

        string time = DateTimeOffset.FromUnixTimeMilliseconds(body.ScannedAt)
            .ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        builder.AppendLine($"码制：{item.Symbology}");
        builder.AppendLine($"引擎：{body.Engine}" + (body.DecodeMs > 0 ? $"（{body.DecodeMs} ms）" : string.Empty));
        builder.AppendLine($"时间：{time}");
        builder.AppendLine();

        builder.AppendLine("解码文本：");
        builder.AppendLine(EscapeForDisplay(body.Text));
        builder.AppendLine();

        builder.AppendLine("GS1 规范串：");
        builder.AppendLine(string.IsNullOrEmpty(body.Gs1?.Canonical) ? "（无）" : body.Gs1!.Canonical);
        builder.AppendLine();

        builder.AppendLine("UDI 字段：");
        if (body.Udi is { } udi)
        {
            builder.AppendLine($"  DI：{OrDash(udi.Di)}");
            if (!string.IsNullOrEmpty(udi.Gtin) && !string.Equals(udi.Gtin, udi.Di, StringComparison.Ordinal))
            {
                builder.AppendLine($"  GTIN：{udi.Gtin}");
            }

            builder.AppendLine($"  批号：{OrDash(udi.Lot)}");
            builder.AppendLine($"  序列号：{OrDash(udi.Ser)}");
            builder.AppendLine($"  生产日期：{OrDash(udi.Mfg)}");
            builder.AppendLine($"  有效期：{OrDash(udi.Exp)}");
            builder.AppendLine($"  数量：{udi.Qty?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
            builder.AppendLine($"  体系：{udi.System}");
        }
        else
        {
            builder.AppendLine("  （无）");
        }

        builder.AppendLine();
        builder.AppendLine("GS1 字段：");
        if (body.Gs1 is { Elements.Count: > 0 } gs1)
        {
            foreach (ScanElementDto element in gs1.Elements)
            {
                builder.Append($"  ({element.Ai}) {element.Value}");
                if (!element.Valid)
                {
                    builder.Append(" [无效]");
                }

                if (element.GsTerminated)
                {
                    builder.Append(" [GS]");
                }

                builder.AppendLine();
            }
        }
        else
        {
            builder.AppendLine("  （无）");
        }

        if (body.Gs1 is { Warnings.Count: > 0 } gs1Warnings)
        {
            builder.AppendLine();
            builder.AppendLine("警告：");
            foreach (Gs1WarningDto warning in gs1Warnings.Warnings)
            {
                builder.Append("  ").Append(warning.Code).Append("：").AppendLine(warning.Message);
            }
        }

        builder.AppendLine();
        builder.AppendLine("原始字节（Hex）：");
        builder.AppendLine(OrDash(body.RawHex));
        return builder.ToString();
    }

    private static string EscapeForDisplay(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "（空）";
        }

        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            switch (c)
            {
                case '\u001D':
                    builder.Append("␝");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (char.IsControl(c))
                    {
                        builder.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        return builder.ToString();
    }

    private static string OrDash(string? value) => string.IsNullOrWhiteSpace(value) ? "-" : value;

    private static string ShortId(string id) => id.Length <= 8 ? id : id[..8];
}
