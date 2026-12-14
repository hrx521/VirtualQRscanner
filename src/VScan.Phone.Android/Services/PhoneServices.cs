namespace VScan.Phone.Services;

/// <summary>进程级单例；Avalonia 页面与原生相机 Activity 通过它协作。</summary>
public static class PhoneServices
{
    public static PhoneSession Session { get; set; } = null!;

    /// <summary>由 MainActivity 注册：打开原生扫码页；参数表示是否连续扫码。</summary>
    public static Action<bool>? RequestScan { get; set; }
}
