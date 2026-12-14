using System.Net.WebSockets;
using System.Text;
using VScan.Protocol;

namespace VScan.Server;

/// <summary>一台已连接设备（手机）的会话。</summary>
public sealed class DeviceSession
{
    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private int _closed;

    internal DeviceSession(WebSocket socket)
    {
        _socket = socket;
    }

    public string SessionId { get; } = MessageId.New()[..10];

    public string DeviceId { get; private set; } = string.Empty;

    public string DeviceName { get; private set; } = string.Empty;

    /// <summary>是否已通过配对（未启用配对时恒为 true）。</summary>
    public bool IsPaired { get; private set; }

    public bool IsOpen => _socket.State == WebSocketState.Open;

    internal void Bind(string deviceId, string deviceName, bool paired)
    {
        DeviceId = deviceId;
        DeviceName = deviceName;
        IsPaired = paired;
    }

    internal void MarkPaired() => IsPaired = true;

    internal async Task SendAsync(Envelope envelope, CancellationToken cancellationToken)
    {
        if (_socket.State != WebSocketState.Open)
        {
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(ProtocolCodec.Serialize(envelope));

        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                await _socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, cancellationToken);
            }
        }
        catch (WebSocketException)
        {
            // 对端已断开：由接收循环负责收尾。
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task CloseAsync(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1)
        {
            return;
        }

        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, reason, CancellationToken.None);
            }
        }
        catch (WebSocketException)
        {
        }
        catch (OperationCanceledException)
        {
        }
    }
}
