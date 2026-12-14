using System.Collections.ObjectModel;
using System.Security.Cryptography.X509Certificates;
using Avalonia.Threading;
using VScan.Core.Models;
using VScan.Desktop.Models;
using VScan.Injection;
using VScan.Protocol;
using VScan.Server;

namespace VScan.Desktop.Services;

/// <summary>
/// PC 端宿主：WS 服务端 + 注入器 + 历史。收到 scan 后：
/// 用 RawHex 重新解析 → 渲染规范串 → 注入前台焦点 → 回执。
/// </summary>
public sealed class ScanHostService : IAsyncDisposable
{
    private readonly ScanServer _server;
    private readonly KeyboardInjector _injector = new();
    private readonly IHistoryStore? _historyStore;

    public ScanHostService(
        string pcId,
        string pcName,
        IPairingStore? pairingStore = null,
        IHistoryStore? historyStore = null,
        X509Certificate2? tlsCertificate = null)
    {
        _historyStore = historyStore;

        _server = new ScanServer(new ScanServerOptions
        {
            Host = "0.0.0.0",
            Port = 47100,
            PcId = pcId,
            PcName = pcName,
            RequirePairing = true,
            DiscoveryPort = 47101,
            Pairing = new PairingService(store: pairingStore),
            Certificate = tlsCertificate,
        });

        _server.ScanHandler = HandleScanAsync;
        _server.DeviceConnected += (_, _) => StateChanged?.Invoke();
        _server.DeviceDisconnected += (_, _) => StateChanged?.Invoke();

        if (historyStore is not null)
        {
            foreach (ScanHistoryItem item in historyStore.Load())
            {
                History.Add(item);
            }
        }
    }

    public ScanServer Server => _server;

    public ObservableCollection<ScanHistoryItem> History { get; } = [];

    public event Action? StateChanged;

    public bool Paused { get; set; }

    /// <summary>结尾键：Enter / Tab / None。</summary>
    public string Terminator { get; set; } = "Enter";

    public IReadOnlyCollection<DeviceSession> Sessions => _server.Sessions;

    public Task StartAsync() => _server.StartAsync();

    public PairToken CreatePairingToken() => _server.Pairing.CreateToken();

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    private async Task<ScanAckBody> HandleScanAsync(ScanBody body, CancellationToken cancellationToken)
    {
        var core = ScanMapper.ToCore(body);
        string output = core.Gs1.Canonical;

        if (Paused)
        {
            return new ScanAckBody
            {
                ScanId = body.ScanId,
                Result = AckResults.Skipped,
                Text = output,
                Error = "paused",
            };
        }

        if (!core.IsInjectable)
        {
            AddHistory(new ScanHistoryItem
            {
                Time = DateTime.Now.ToString("HH:mm:ss"),
                Canonical = output,
                Result = $"解析未通过({core.Gs1.Fidelity})",
                Lot = core.Udi.Lot ?? string.Empty,
                Exp = core.Udi.ExpiryDate?.ToString("yyyy-MM-dd") ?? string.Empty,
                RawHex = body.RawHex,
                Process = "-",
                Device = body.Engine,
            });

            return new ScanAckBody
            {
                ScanId = body.ScanId,
                Result = AckResults.Failed,
                Text = output,
                Error = $"not-injectable:{core.Gs1.Fidelity}",
            };
        }

        var options = new InjectOptions
        {
            Terminator = Terminator switch
            {
                "Tab" => KeyTerminator.Tab,
                "None" => KeyTerminator.None,
                _ => KeyTerminator.Enter,
            },
        };

        InjectResult result;
        try
        {
            result = await _injector.TypeAsync(output, options, cancellationToken);
        }
        catch (Exception exception)
        {
            result = InjectResult.Failed(exception.Message);
        }

        string process = result.Target?.ProcessName ?? "-";
        string outcome = result.Success
            ? result.UsedClipboard ? "已注入(剪贴板)" : "已注入"
            : "注入失败";

        AddHistory(new ScanHistoryItem
        {
            Time = DateTime.Now.ToString("HH:mm:ss"),
            Canonical = output,
            Result = outcome,
            Lot = core.Udi.Lot ?? string.Empty,
            Exp = core.Udi.ExpiryDate?.ToString("yyyy-MM-dd") ?? string.Empty,
            RawHex = body.RawHex,
            Process = process,
            Device = body.Engine,
        });

        return new ScanAckBody
        {
            ScanId = body.ScanId,
            Result = result.Success ? AckResults.Injected : AckResults.Failed,
            Text = output,
            Error = result.Error,
            TargetProcess = process,
        };
    }

    private void AddHistory(ScanHistoryItem item)
    {
        void Insert()
        {
            History.Insert(0, item);
            while (History.Count > 200)
            {
                History.RemoveAt(History.Count - 1);
            }

            _historyStore?.Save(History);
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Insert();
        }
        else
        {
            Dispatcher.UIThread.Post(Insert);
        }
    }
}
