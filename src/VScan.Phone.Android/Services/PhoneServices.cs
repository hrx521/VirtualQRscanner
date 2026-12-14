namespace VScan.Phone.Services;

/// <summary>进程级单例；Avalonia 页面与原生相机 Activity 通过它协作。</summary>
public static class PhoneServices
{
    public static PhoneSession Session { get; set; } = null!;

    /// <summary>由 MainActivity 注册：打开原生扫码页；参数表示是否连续扫码。</summary>
    public static Action<bool>? RequestScan { get; set; }

    /// <summary>由 MainActivity 注册：打开配对二维码扫码页。</summary>
    public static Action? RequestPairingScan { get; set; }

    private static string? _pendingPairingUri;

    /// <summary>配对二维码扫描完成。即使 UI 暂时未加载，载荷也会保留到下一次消费。</summary>
    public static event Action<string>? PairingQrScanned;

    public static void NotifyPairingQrScanned(string uri)
    {
        _pendingPairingUri = uri;
        PairingQrScanned?.Invoke(uri);
    }

    public static string? ConsumePendingPairingUri()
        => Interlocked.Exchange(ref _pendingPairingUri, null);
}
