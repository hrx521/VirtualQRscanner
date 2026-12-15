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

    /// <summary>
    /// 是否把扫码结果发送到 PC。默认关闭：关闭时扫码只在本机解析并记录；
    /// 打开后需要有效连接/授权才可扫码，并恢复自动发送/注入流程。跨启动保存。
    /// </summary>
    public bool SendToPc
    {
        get => _prefs.GetBoolean("sendToPc", false);
        set => _prefs.Edit()?.PutBoolean("sendToPc", value)?.Apply();
    }

    public bool IsConnected => _client?.IsConnected == true;

    /// <summary>
    /// 当前模式下是否允许扫码：仅本机模式始终允许；发送到 PC 模式需要已连接过
    /// （或自动重连中）且授权有效；暂时断线由离线队列兜底。
    /// </summary>
    public bool CanScan
    {
        get
        {
            if (!SendToPc)
            {
                return true;
            }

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

    /// <summary>删除单条历史并立即持久化；返回是否删除了记录。</summary>
    public bool RemoveHistory(string scanId)
    {
        if (string.IsNullOrEmpty(scanId))
        {
            return false;
        }

        bool removed;
        lock (_gate)
        {
            removed = _history.RemoveAll(item => string.Equals(item.ScanId, scanId, StringComparison.Ordinal)) > 0;
            if (removed)
            {
                SaveHistoryLocked();
            }
        }

        if (removed)
        {
            HistoryChanged?.Invoke();
        }

        return removed;
    }

    /// <summary>清空全部历史并立即持久化。</summary>
    public int ClearHistory()
    {
        int removed;
        lock (_gate)
        {
            removed = _history.Count;
            if (removed == 0)
            {
                return 0;
            }

            _history.Clear();
            SaveHistoryLocked();
        }

        HistoryChanged?.Invoke();
        return removed;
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

    /// <summary>
    /// 把一次扫码结果加入本地历史；仅本机模式直接结束，发送到 PC 模式再交给
    /// ScanClient（未连接时走其离线队列）。
    /// </summary>
    public async Task SendAsync(ScanBody body)
    {
        ArgumentNullException.ThrowIfNull(body);

        var item = new PhoneHistoryItem(body);
        bool sendToPc = SendToPc;
        if (!sendToPc)
        {
            item.AckResult = PhoneHistoryItem.LocalAckResult;
            item.AckText = PhoneHistoryItem.LocalAckText;
        }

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

        if (!sendToPc)
        {
            return;
        }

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
