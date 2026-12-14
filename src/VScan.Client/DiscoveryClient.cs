using System.Net;
using System.Net.Sockets;
using VScan.Protocol;

namespace VScan.Client;

/// <summary>一次 UDP 发现的完整结果：PC 信息 + 回复包的来源地址（手机连接用）。</summary>
public sealed record DiscoveredPc(DiscoveryInfo Info, IPAddress Address);

/// <summary>UDP 发现客户端：广播 who 并收集 PC 回复。</summary>
public static class DiscoveryClient
{
    public static async Task<IReadOnlyList<DiscoveryInfo>> DiscoverAsync(
        TimeSpan timeout,
        int port = DiscoveryProtocol.Port,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DiscoveredPc> found = await DiscoverEndpointsAsync(timeout, port, cancellationToken)
            .ConfigureAwait(false);
        return found.Select(item => item.Info).ToList();
    }

    public static async Task<IReadOnlyList<DiscoveredPc>> DiscoverEndpointsAsync(
        TimeSpan timeout,
        int port = DiscoveryProtocol.Port,
        CancellationToken cancellationToken = default)
    {
        using var udp = new UdpClient { EnableBroadcast = true };
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

        byte[] who = DiscoveryProtocol.EncodeWho();

        await SendQuietlyAsync(udp, who, new IPEndPoint(IPAddress.Broadcast, port), cancellationToken)
            .ConfigureAwait(false);
        await SendQuietlyAsync(udp, who, new IPEndPoint(IPAddress.Loopback, port), cancellationToken)
            .ConfigureAwait(false);

        var results = new List<DiscoveredPc>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.CancelAfter(timeout);

        while (true)
        {
            try
            {
                UdpReceiveResult received = await udp.ReceiveAsync(window.Token).ConfigureAwait(false);
                DiscoveryInfo? info = DiscoveryProtocol.ParseInfo(received.Buffer);
                if (info is not null && seen.Add(info.PcId))
                {
                    IPAddress address = received.RemoteEndPoint.Address;
                    if (address.IsIPv4MappedToIPv6)
                    {
                        address = address.MapToIPv4();
                    }

                    results.Add(new DiscoveredPc(info, address));
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
        }

        return results;
    }

    private static async Task SendQuietlyAsync(
        UdpClient udp,
        byte[] payload,
        IPEndPoint target,
        CancellationToken cancellationToken)
    {
        try
        {
            await udp.SendAsync(payload, target, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            // 广播地址在部分网络/沙箱不可用，忽略；回环那一路仍会送达。
        }
    }
}
