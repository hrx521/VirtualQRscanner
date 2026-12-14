using Android.Content;
using Android.Net.Wifi;
using VScan.Client;
using VScan.Protocol;

namespace VScan.Phone.Services;

/// <summary>手机端局域网发现：持有 Wi-Fi MulticastLock 时执行 UDP who/disc。</summary>
public static class PhoneDiscovery
{
    public static async Task<IReadOnlyList<DiscoveredPc>> DiscoverAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        WifiManager.MulticastLock? multicastLock = null;
        bool lockAcquired = false;

        try
        {
            if (Android.App.Application.Context.GetSystemService(Context.WifiService) is WifiManager wifi)
            {
                multicastLock = wifi.CreateMulticastLock("vscan-discovery");
                if (multicastLock is not null)
                {
                    multicastLock.SetReferenceCounted(false);
                    try
                    {
                        multicastLock.Acquire();
                        lockAcquired = true;
                    }
                    catch (Exception exception)
                    {
                        Android.Util.Log.Warn("VScan", "获取 MulticastLock 失败: " + exception.Message);
                    }
                }
            }

            return await DiscoveryClient.DiscoverEndpointsAsync(
                    timeout,
                    DiscoveryProtocol.Port,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (lockAcquired)
            {
                try
                {
                    multicastLock?.Release();
                }
                catch (Exception)
                {
                    // 释放失败不影响发现结果。
                }
            }
        }
    }
}
