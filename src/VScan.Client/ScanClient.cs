using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using VScan.Protocol;

namespace VScan.Client;

public sealed record ScanClientOptions
{
    public required Uri ServerUri { get; init; }
    public required string DeviceId { get; init; }
    public required string DeviceName { get; init; }
    public string AppVersion { get; init; } = "0.1.0";
    public int MaxOfflineQueue { get; init; } = 500;
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan AckTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public bool AutoReconnect { get; init; } = true;

    /// <summary>服务端证书指纹（SHA-256 十六进制）。设置后只信任该证书；null 表示不做校验（仅限本机调试）。</summary>
    public string? PinnedFingerprint { get; init; }
}

/// <summary>
/// 手机端 WS 客户端：握手、发送扫码、等待回执、断线重连、离线队列补发。
/// </summary>
public sealed class ScanClient : IAsyncDisposable
{
    private readonly ScanClientOptions _options;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ScanAckBody>> _pending = new(StringComparer.Ordinal);
    private readonly object _queueLock = new();
    private readonly Queue<ScanBody> _offline = new();
    private readonly CancellationTokenSource _lifetime = new();

    private ClientWebSocket? _socket;
    private TaskCompletionSource<HelloOkBody>? _hello;
    private Task? _monitor;
    private long _sequence;

    public ScanClient(ScanClientOptions options) => _options = options;

    public bool IsConnected => _socket?.State == WebSocketState.Open;

    public event Action<ScanAckBody>? AckReceived;

    public event Action<HelloOkBody>? HelloOkReceived;

    public int OfflineCount
    {
        get
        {
            lock (_queueLock)
            {
                return _offline.Count;
            }
        }
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        await ConnectCoreAsync(cancellationToken).ConfigureAwait(false);

        if (_options.AutoReconnect)
        {
            _monitor ??= Task.Run(() => MonitorAsync(_lifetime.Token), CancellationToken.None);
        }
    }

    public async Task<ScanAckBody?> SendScanAsync(ScanBody body, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(body);

        if (!IsConnected)
        {
            Enqueue(body);
            return null;
        }

        return await SendOnceAsync(body, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>发送心跳，返回 RTT。</summary>
    public async Task<TimeSpan?> PingAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConnected)
        {
            return null;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pong = tcs;

        await SendEnvelopeAsync(Envelope.Create(MessageTypes.Ping, new { }, _options.DeviceId), cancellationToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.AckTimeout);
        try
        {
            await tcs.Task.WaitAsync(timeout.Token);
            return System.Diagnostics.Stopwatch.GetElapsedTime(started);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();

        try
        {
            if (_socket is { State: WebSocketState.Open })
            {
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "client-dispose", CancellationToken.None);
            }
        }
        catch (WebSocketException)
        {
        }

        _socket?.Dispose();
        _lifetime.Dispose();
    }

    private TaskCompletionSource<bool>? _pong;

    private async Task ConnectCoreAsync(CancellationToken cancellationToken)
    {
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol(ProtocolVersion.WebSocketSubProtocol);

        if (!string.IsNullOrEmpty(_options.PinnedFingerprint))
        {
            string expected = _options.PinnedFingerprint;
            socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            {
                if (certificate is null)
                {
                    return false;
                }

                using var actual = System.Security.Cryptography.X509Certificates.X509CertificateLoader
                    .LoadCertificate(certificate.GetRawCertData());
                string fingerprint = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(actual.RawData));
                return string.Equals(fingerprint, expected, StringComparison.OrdinalIgnoreCase);
            };
        }

        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(_options.ConnectTimeout);
            await socket.ConnectAsync(_options.ServerUri, timeout.Token).ConfigureAwait(false);
        }

        _socket = socket;
        _hello = new TaskCompletionSource<HelloOkBody>(TaskCreationOptions.RunContinuationsAsynchronously);

        _ = Task.Run(() => ReceiveLoopAsync(socket, _lifetime.Token), CancellationToken.None);

        await SendEnvelopeAsync(
            Envelope.Create(
                MessageTypes.Hello,
                new HelloBody
                {
                    DeviceId = _options.DeviceId,
                    DeviceName = _options.DeviceName,
                    AppVersion = _options.AppVersion,
                    Caps = ["batch", "control"],
                },
                _options.DeviceId),
            cancellationToken).ConfigureAwait(false);

        using var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        helloTimeout.CancelAfter(_options.ConnectTimeout);

        try
        {
            await _hello.Task.WaitAsync(helloTimeout.Token).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            _socket = null;
            throw;
        }

        await FlushOfflineAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        int backoffMs = 500;

        while (!cancellationToken.IsCancellationRequested)
        {
            if (!IsConnected)
            {
                try
                {
                    await ConnectCoreAsync(cancellationToken).ConfigureAwait(false);
                    backoffMs = 500;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    backoffMs = Math.Min(backoffMs * 2, 30_000);
                }
            }

            try
            {
                await Task.Delay(backoffMs, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();

        try
        {
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                ValueWebSocketReceiveResult result =
                    await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                message.Write(buffer, 0, result.Count);
                if (message.Length > 64 * 1024)
                {
                    message.SetLength(0);
                    continue;
                }

                if (!result.EndOfMessage)
                {
                    continue;
                }

                string json = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
                Dispatch(json);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        finally
        {
            if (ReferenceEquals(_socket, socket))
            {
                _socket = null;
            }

            FailPending();
        }
    }

    private void Dispatch(string json)
    {
        if (!ProtocolCodec.TryParse(json, out var envelope, out _) || envelope is null)
        {
            return;
        }

        switch (envelope.Type)
        {
            case MessageTypes.HelloOk:
            {
                var body = ProtocolCodec.ReadBody<HelloOkBody>(envelope);
                if (body is not null)
                {
                    _hello?.TrySetResult(body);
                    HelloOkReceived?.Invoke(body);
                }

                break;
            }

            case MessageTypes.ScanAck:
            {
                var ack = ProtocolCodec.ReadBody<ScanAckBody>(envelope);
                if (ack is not null)
                {
                    if (_pending.TryRemove(ack.ScanId, out var pending))
                    {
                        pending.TrySetResult(ack);
                    }

                    AckReceived?.Invoke(ack);
                }

                break;
            }

            case MessageTypes.Pong:
                _pong?.TrySetResult(true);
                break;

            case MessageTypes.Error:
                // 协议层错误（版本/格式/限流）：记录到调试输出，等待上层重连或提示。
                break;

            default:
                break;
        }
    }

    private async Task<ScanAckBody?> SendOnceAsync(ScanBody body, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<ScanAckBody>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[body.ScanId] = completion;

        try
        {
            var envelope = Envelope.Create(
                MessageTypes.Scan,
                body,
                _options.DeviceId,
                Interlocked.Increment(ref _sequence));

            await SendEnvelopeAsync(envelope, cancellationToken).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.AckTimeout);
            return await completion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _pending.TryRemove(body.ScanId, out _);
        }
    }

    private async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken)
    {
        var socket = _socket ?? throw new InvalidOperationException("未连接");
        byte[] bytes = Encoding.UTF8.GetBytes(ProtocolCodec.Serialize(envelope));

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task FlushOfflineAsync(CancellationToken cancellationToken)
    {
        while (TryDequeue(out var body))
        {
            var ack = await SendOnceAsync(body, cancellationToken).ConfigureAwait(false);
            if (ack is null)
            {
                Enqueue(body);
                return;
            }
        }
    }

    private void Enqueue(ScanBody body)
    {
        lock (_queueLock)
        {
            if (_offline.Count >= _options.MaxOfflineQueue)
            {
                _offline.Dequeue();
            }

            _offline.Enqueue(body);
        }
    }

    private bool TryDequeue(out ScanBody body)
    {
        lock (_queueLock)
        {
            if (_offline.Count > 0)
            {
                body = _offline.Dequeue();
                return true;
            }
        }

        body = null!;
        return false;
    }

    private void FailPending()
    {
        foreach (var key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out var pending))
            {
                pending.TrySetCanceled();
            }
        }
    }
}
