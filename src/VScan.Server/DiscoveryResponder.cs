using System.Net;
using System.Net.Sockets;
using VScan.Protocol;

namespace VScan.Server;

/// <summary>UDP 发现响应器：收到 vscan.who 就单播回复本机信息。</summary>
public sealed class DiscoveryResponder : IDisposable
{
    private readonly UdpClient _udp;
    private readonly DiscoveryInfo _info;
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _loop;

    public DiscoveryResponder(int port, DiscoveryInfo info)
    {
        _info = info;
        _udp = new UdpClient();
        _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
        _udp.EnableBroadcast = true;
    }

    public void Start() => _loop ??= Task.Run(() => LoopAsync(_lifetime.Token), CancellationToken.None);

    public void Dispose()
    {
        _lifetime.Cancel();
        _udp.Dispose();
        _lifetime.Dispose();
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try
            {
                received = await _udp.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            if (DiscoveryProtocol.ParseWho(received.Buffer) is null)
            {
                continue;
            }

            try
            {
                await _udp.SendAsync(
                    DiscoveryProtocol.EncodeInfo(_info),
                    received.RemoteEndPoint,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }
}
