using System.Collections.ObjectModel;
using System.Security.Cryptography.X509Certificates;
using Avalonia.Threading;
using VScan.Core.Injection;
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

    /// <summary>没有完整 UDI 结构时是否也注入（默认开启）。</summary>
    public bool InjectNonUdi { get; set; } = true;

    /// <summary>非 UDI 注入文本策略（默认优先 GS1 规范串）。</summary>
    public NonUdiTextStrategy NonUdiTextStrategy { get; set; } = NonUdiTextStrategy.Canonical;

    /// <summary>设置持久化；由 App 注入。界面改动后调用 <see cref="SaveSettings"/>。</summary>
    public DesktopSettingsStore? SettingsStore { get; set; }

    public void SaveSettings()
    {
        SettingsStore?.Save(new DesktopSettings
        {
            InjectNonUdi = InjectNonUdi,
            NonUdiTextStrategy = NonUdiTextStrategy,
        });
    }

    public IReadOnlyCollection<DeviceSession> Sessions => _server.Sessions;

    /// <summary>删除单条历史并立即持久化；由 UI 线程调用。</summary>
    public bool RemoveHistory(ScanHistoryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!History.Remove(item))
        {
            return false;
        }

        _historyStore?.Save(History);
        return true;
    }

    /// <summary>清空全部历史并立即持久化；由 UI 线程调用。</summary>
    public void ClearHistory()
    {
        if (History.Count == 0)
        {
            return;
        }

        History.Clear();
        _historyStore?.Save(History);
    }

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

        InjectionDecision decision = InjectionPolicy.Decide(core, InjectNonUdi, NonUdiTextStrategy);
        if (!decision.ShouldInject)
        {
            string skipText = string.IsNullOrEmpty(decision.Text) ? output : decision.Text;
            AddHistory(new ScanHistoryItem
            {
                Time = DateTime.Now.ToString("HH:mm:ss"),
                Canonical = skipText,
                Result = decision.IsNonUdi
                    ? NonUdiSkipLabel(decision.SkipReason)
                    : $"解析未通过({core.Gs1.Fidelity})",
                Lot = core.Udi.Lot ?? string.Empty,
                Exp = core.Udi.ExpiryDate?.ToString("yyyy-MM-dd") ?? string.Empty,
                RawHex = body.RawHex,
                Process = "-",
                Device = body.Engine,
            });

            return new ScanAckBody
            {
                ScanId = body.ScanId,
                Result = AckResults.Skipped,
                Text = skipText,
                Error = decision.SkipReason ?? $"not-injectable:{core.Gs1.Fidelity}",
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
            result = await _injector.TypeAsync(decision.Text, options, cancellationToken);
        }
        catch (Exception exception)
        {
            result = InjectResult.Failed(exception.Message);
        }

        string process = result.Target?.ProcessName ?? "-";
        string outcome = (decision.IsNonUdi, result.Success, result.UsedClipboard) switch
        {
            (false, true, true) => "已注入(剪贴板)",
            (false, true, false) => "已注入",
            (true, true, true) => "已注入(非 UDI/剪贴板)",
            (true, true, false) => "已注入(非 UDI)",
            (true, false, _) => "注入失败(非 UDI)",
            _ => "注入失败",
        };

        AddHistory(new ScanHistoryItem
        {
            Time = DateTime.Now.ToString("HH:mm:ss"),
            Canonical = decision.Text,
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
            Text = decision.Text,
            Error = result.Error,
            TargetProcess = process,
        };
    }

    private static string NonUdiSkipLabel(string? reason) => reason switch
    {
        "non-udi-disabled" => "非 UDI，按设置跳过",
        "non-udi-too-long" => "非 UDI，文本过长",
        "non-udi-empty" => "非 UDI，无文本",
        _ => "非 UDI，跳过",
    };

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
