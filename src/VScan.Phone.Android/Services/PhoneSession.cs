using Android.Content;
using Android.OS;
using VScan.Client;
using VScan.Phone.Models;
using VScan.Protocol;

namespace VScan.Phone.Services;

/// <summary>
/// 手机端会话：管理到 PC 的 WebSocket 连接、配对、扫码回执与最近历史。
/// 与 Avalonia 解耦，状态变化通过事件通知 UI；事件可能来自后台线程。
/// </summary>
public sealed class PhoneSession
{
    private const int MaxHistory = 200;

    private readonly ISharedPreferences _prefs;
    private readonly PhoneHistoryStore _historyStore;
    private readonly object _gate = new();
    private readonly List<PhoneHistoryItem> _history = [];
    private ScanClient? _client;
    private string _host;
    private int _port;
    private string _fingerprint;
    private string _token;
    private string _status = "未连接";
    private bool _authorized;
    private int _connecting;

    public PhoneSession(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _prefs = context.GetSharedPreferences("vscan", FileCreationMode.Private)
            ?? throw new InvalidOperationException("无法打开应用偏好设置");

        _host = _prefs.GetString("host", string.Empty) ?? string.Empty;
        _port = _prefs.GetInt("port", 47100);
        _fingerprint = _prefs.GetString("tlsFingerprint", string.Empty) ?? string.Empty;
        _token = _prefs.GetString("token", string.Empty) ?? string.Empty;

        string? deviceId = _prefs.GetString("deviceId", null);
        if (string.IsNullOrEmpty(deviceId))
        {
            deviceId = Guid.CreateVersion7().ToString("N");
            _prefs.Edit()?.PutString("deviceId", deviceId)?.Apply();
        }

        DeviceId = deviceId;
        DeviceName = Build.Model ?? "Android";

        string filesDir = context.FilesDir?.AbsolutePath
            ?? throw new InvalidOperationException("无法定位应用私有目录");
        _historyStore = new PhoneHistoryStore(filesDir);
        _history.AddRange(_historyStore.Load());
    }

    public string DeviceId { get; }

    public string DeviceName { get; }

    public string Host
    {
        get
        {
            lock (_gate)
            {
                return _host;
            }
        }
    }

    public int Port
    {
        get
        {
            lock (_gate)
            {
                return _port;
            }
        }
    }

    public string Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    /// <summary>TLS 证书 SHA-256 指纹；空字符串表示明文 ws。</summary>
    public string Fingerprint
    {
        get
        {
            lock (_gate)
            {
                return _fingerprint;
            }
        }
    }

    /// <summary>连续扫码偏好，跨启动保存。</summary>
    public bool ContinuousScan
    {
        get => _prefs.GetBoolean("continuous", false);
        set => _prefs.Edit()?.PutBoolean("continuous", value)?.Apply();
    }

    public bool IsConnected => _client?.IsConnected == true;

    /// <summary>已连接过（或正在自动重连）且授权有效时允许扫码；暂时断线由离线队列兜底。</summary>
    public bool CanScan
    {
        get
        {
            lock (_gate)
            {
                return _client is not null && _authorized;
            }
        }
    }

    public bool IsAuthorized
    {
        get
        {
            lock (_gate)
            {
                return _authorized;
            }
        }
    }

    /// <summary>连接、配对、授权状态或错误信息变化。</summary>
    public event Action? StateChanged;

    /// <summary>历史记录新增或回执更新。</summary>
    public event Action? HistoryChanged;

    public IReadOnlyList<PhoneHistoryItem> GetHistory()
    {
        lock (_gate)
        {
            return [.. _history];
        }
    }

    public Task ConnectAsync(string host, int port) => ConnectAsync(host, port, _fingerprint);

    public async Task ConnectAsync(string host, int port, string? fingerprint)
    {
        host = host.Trim();
        if (string.IsNullOrEmpty(host))
        {
            SetStatus("请填写 PC 的局域网地址");
            return;
        }

        if (port is < 1 or > 65535)
        {
            SetStatus("端口必须在 1–65535 之间");
            return;
        }

        string normalizedFingerprint = fingerprint?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalizedFingerprint.Length > 0
            && (normalizedFingerprint.Length != 64 || !normalizedFingerprint.All(char.IsAsciiHexDigit)))
        {
            SetStatus("TLS 指纹应为 64 位十六进制");
            return;
        }

        if (Interlocked.Exchange(ref _connecting, 1) == 1)
        {
            return;
        }

        try
        {
            await DisconnectCoreAsync("连接中…").ConfigureAwait(false);

            lock (_gate)
            {
                _host = host;
                _port = port;
                _fingerprint = normalizedFingerprint;
            }

            _prefs.Edit()
                ?.PutString("host", host)
                ?.PutInt("port", port)
                ?.PutString("tlsFingerprint", normalizedFingerprint)
                ?.Apply();

            string scheme = normalizedFingerprint.Length > 0 ? "wss" : "ws";
            var options = new ScanClientOptions
            {
                ServerUri = new Uri($"{scheme}://{host}:{port}/ws"),
                DeviceId = DeviceId,
                DeviceName = DeviceName,
                DeviceToken = string.IsNullOrEmpty(_token) ? null : _token,
                PinnedFingerprint = normalizedFingerprint.Length > 0 ? normalizedFingerprint : null,
            };

            var client = new ScanClient(options);
            client.AckReceived += OnAck;
            client.Paired += OnPaired;
            client.PairingRequired += OnPairingRequired;

            lock (_gate)
            {
                _client = client;
                _authorized = false;
                _status = "连接中…";
            }

            StateChanged?.Invoke();

            try
            {
                await client.ConnectAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                bool current;
                lock (_gate)
                {
                    current = ReferenceEquals(_client, client);
                    if (current)
                    {
                        _client = null;
                        _authorized = false;
                        _status = "连接失败：" + exception.Message;
                    }
                }

                if (current)
                {
                    await client.DisposeAsync().ConfigureAwait(false);
                    StateChanged?.Invoke();
                }

                return;
            }

            bool authorized = !client.RequiresPairing;
            lock (_gate)
            {
                if (ReferenceEquals(_client, client))
                {
                    _authorized = authorized;
                    _status = authorized ? "已连接，已授权" : "已连接，需要配对";
                }
            }

            StateChanged?.Invoke();
        }
        catch (Exception exception)
        {
            SetStatus("连接失败：" + exception.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _connecting, 0);
        }
    }

    public async Task DisconnectAsync()
    {
        await DisconnectCoreAsync("未连接").ConfigureAwait(false);
        StateChanged?.Invoke();
    }

    public async Task PairAsync(string code)
    {
        ScanClient? client = _client;
        if (client is null || !client.IsConnected)
        {
            SetStatus("请先连接 PC");
            return;
        }

        code = code.Trim();
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            SetStatus("配对码是 6 位数字");
            return;
        }

        SetStatus("配对中…");
        bool ok = await client.PairAsync(code).ConfigureAwait(false);
        if (ok)
        {
            lock (_gate)
            {
                _authorized = true;
            }

            SetStatus("配对成功");
        }
        else
        {
            SetStatus("配对失败：配对码错误或已过期");
        }
    }

    /// <summary>把一次扫码结果加入历史并发送到 PC；未连接时交给客户端的离线队列。</summary>
    public async Task SendAsync(ScanBody body)
    {
        ArgumentNullException.ThrowIfNull(body);

        var item = new PhoneHistoryItem(body);
        lock (_gate)
        {
            _history.Insert(0, item);
            if (_history.Count > MaxHistory)
            {
                _history.RemoveRange(MaxHistory, _history.Count - MaxHistory);
            }

            SaveHistoryLocked();
        }

        HistoryChanged?.Invoke();

        ScanClient? client = _client;
        if (client is null)
        {
            lock (_gate)
            {
                item.AckText = "未连接，未发送";
                SaveHistoryLocked();
            }

            HistoryChanged?.Invoke();
            return;
        }

        try
        {
            ScanAckBody? ack = await client.SendScanAsync(body).ConfigureAwait(false);
            if (ack is null)
            {
                bool connected = client.IsConnected;
                lock (_gate)
                {
                    item.AckText = connected ? "等待回执超时" : "离线，已入队";
                    SaveHistoryLocked();
                }

                HistoryChanged?.Invoke();
            }
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                item.AckResult = AckResults.Failed;
                item.AckText = "发送失败：" + exception.Message;
                SaveHistoryLocked();
            }

            HistoryChanged?.Invoke();
        }
    }

    private async Task DisconnectCoreAsync(string status)
    {
        ScanClient? client;
        lock (_gate)
        {
            client = _client;
            _client = null;
            _authorized = false;
            _status = status;
        }

        if (client is not null)
        {
            client.AckReceived -= OnAck;
            client.Paired -= OnPaired;
            client.PairingRequired -= OnPairingRequired;
            await client.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void OnAck(ScanAckBody ack)
    {
        lock (_gate)
        {
            PhoneHistoryItem? item = _history.FirstOrDefault(i => i.ScanId == ack.ScanId);
            if (item is not null)
            {
                item.AckResult = ack.Result;
                item.AckText = DescribeAck(ack);
                SaveHistoryLocked();
            }
        }

        HistoryChanged?.Invoke();
    }

    /// <summary>必须在持有 _gate 时调用，保证写入的历史快照与内存状态一致。</summary>
    private void SaveHistoryLocked() => _historyStore.Save(_history);

    private void OnPaired(PairOkBody body)
    {
        lock (_gate)
        {
            _token = body.DeviceToken;
            _authorized = true;
        }

        _prefs.Edit()?.PutString("token", body.DeviceToken)?.Apply();
    }

    private void OnPairingRequired()
    {
        lock (_gate)
        {
            _authorized = false;
            _status = "设备未配对或令牌已失效，请重新配对";
        }

        StateChanged?.Invoke();
    }

    private static string DescribeAck(ScanAckBody ack)
    {
        string text = ack.Result switch
        {
            AckResults.Injected => "已注入键盘",
            AckResults.Queued => "PC 已排队",
            AckResults.Skipped => "PC 已跳过（不注入）",
            AckResults.Failed => "注入失败",
            _ => "回执：" + ack.Result,
        };

        if (!string.IsNullOrEmpty(ack.TargetProcess))
        {
            text += " → " + ack.TargetProcess;
        }

        if (!string.IsNullOrEmpty(ack.Error))
        {
            text += "（" + ack.Error + "）";
        }

        return text;
    }

    private void SetStatus(string status)
    {
        lock (_gate)
        {
            _status = status;
        }

        StateChanged?.Invoke();
    }
}
