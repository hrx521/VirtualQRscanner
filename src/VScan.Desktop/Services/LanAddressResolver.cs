using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace VScan.Desktop.Services;

/// <summary>选出最可能被同一局域网手机访问到的 IPv4 地址。</summary>
public static class LanAddressResolver
{
    public static string? GetPrimaryIPv4()
    {
        var candidates = new List<Candidate>();

        foreach (NetworkInterface networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up
                || networkInterface.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            IPInterfaceProperties properties = networkInterface.GetIPProperties();
            bool hasIpv4Gateway = properties.GatewayAddresses.Any(gateway =>
                gateway.Address.AddressFamily == AddressFamily.InterNetwork
                && !gateway.Address.Equals(IPAddress.Any));

            foreach (UnicastIPAddressInformation unicast in properties.UnicastAddresses)
            {
                IPAddress address = unicast.Address;
                if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
                {
                    continue;
                }

                byte[] bytes = address.GetAddressBytes();
                if (bytes[0] == 169 && bytes[1] == 254)
                {
                    continue;
                }

                int score = 0;
                if (hasIpv4Gateway)
                {
                    score += 100;
                }

                if (networkInterface.NetworkInterfaceType is NetworkInterfaceType.Wireless80211
                    or NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.GigabitEthernet
                    or NetworkInterfaceType.FastEthernetT
                    or NetworkInterfaceType.FastEthernetFx)
                {
                    score += 30;
                }

                if (IsPrivateV4(bytes))
                {
                    score += 10;
                }

                candidates.Add(new Candidate(score, address.ToString()));
            }
        }

        return candidates
            .OrderByDescending(candidate => candidate.Score)
            .Select(candidate => candidate.Address)
            .FirstOrDefault();
    }

    private static bool IsPrivateV4(byte[] bytes)
        => bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
            || (bytes[0] == 192 && bytes[1] == 168);

    private readonly record struct Candidate(int Score, string Address);
}
