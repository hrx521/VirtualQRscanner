using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VScan.Protocol;

namespace VScan.Server;

public sealed record ScanServerOptions
{
    public string Host { get; init; } = "0.0.0.0";
    public int Port { get; init; } = 47100;
    public required string PcId { get; init; }
    public required string PcName { get; init; }

    /// <summary>提供证书即启用 HTTPS/WSS；为 null 时走明文（仅本机调试）。</summary>
    public System.Security.Cryptography.X509Certificates.X509Certificate2? Certificate { get; init; }

    /// <summary>是否要求设备先配对。关闭时任何客户端都能发码（仅开发用）。</summary>
    public bool RequirePairing { get; init; }

    /// <summary>UDP 发现端口；0 表示不启动发现响应器。</summary>
    public int DiscoveryPort { get; init; }

    /// <summary>注入自定义配对服务（便于测试）；为 null 时内部创建。</summary>
    public PairingService? Pairing { get; init; }
}

/// <summary>
/// 局域网 WS 服务端。职责：接受手机连接、处理握手、把 scan 交给上层管线、回执、幂等去重。
/// 不负责注入，也不判断前台窗口。
/// </summary>
public sealed class ScanServer : IAsyncDisposable
{
    private const int MaxMessageBytes = 64 * 1024;
    private const int AckCacheCapacity = 1024;

    private readonly ScanServerOptions _options;
    private readonly ConcurrentDictionary<string, DeviceSession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ScanAckBody> _ackCache = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _ackOrder = new();

    private WebApplication? _application;
    private DiscoveryResponder? _discovery;

    public ScanServer(ScanServerOptions options)
    {
        _options = options;
        Pairing = options.Pairing ?? new PairingService();
    }

    /// <summary>配对与设备白名单。</summary>
    public PairingService Pairing { get; }

    /// <summary>扫码处理回调；未设置时一律回 queued。</summary>
    public Func<ScanBody, CancellationToken, Task<ScanAckBody>>? ScanHandler { get; set; }

    public event EventHandler<DeviceSession>? DeviceConnected;

    public event EventHandler<DeviceSession>? DeviceDisconnected;

    /// <summary>实际监听端口（Port=0 时为系统分配值）。</summary>
    public int Port { get; private set; }

    /// <summary>启用 TLS 时的证书指纹（SHA-256，十六进制）；明文模式为 null。</summary>
    public string? Fingerprint { get; private set; }

    /// <summary>客户端应使用的 URI scheme。</summary>
    public string Scheme => Fingerprint is null ? "ws" : "wss";

    public int SessionCount => _sessions.Count;

    public IReadOnlyCollection<DeviceSession> Sessions => _sessions.Values.ToArray();

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = "VScan.Server",
        });

        builder.Logging.ClearProviders();

        if (_options.Certificate is { } certificate)
        {
            System.Net.IPAddress address = System.Net.IPAddress.TryParse(_options.Host, out var parsed)
                ? parsed
                : System.Net.IPAddress.Any;

            builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(
                address,
                _options.Port,
                listen => listen.UseHttps(certificate)));

            Fingerprint = SelfSignedCertificate.Fingerprint(certificate);
        }
        else
        {
            builder.WebHost.UseUrls($"http://{_options.Host}:{_options.Port}");
        }

        var application = builder.Build();
        application.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        application.Map("/ws", HandleWebSocketAsync);

        await application.StartAsync(cancellationToken);
        _application = application;
        Port = ResolvePort(application);

        if (_options.DiscoveryPort > 0)
        {
            _discovery = new DiscoveryResponder(_options.DiscoveryPort, new DiscoveryInfo
            {
                PcId = _options.PcId,
                Name = _options.PcName,
                Port = Port,
                Fp = Fingerprint,
                Pairing = _options.RequirePairing,
            });
            _discovery.Start();
        }
    }

    public async Task StopAsync()
    {
        foreach (var session in _sessions.Values)
        {
            await session.CloseAsync("server-stop");
        }

        if (_application is not null)
        {
            await _application.StopAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _discovery?.Dispose();
        _discovery = null;

        await StopAsync();
        if (_application is not null)
        {
            await _application.DisposeAsync();
            _application = null;
        }
    }

    internal async Task HandleMessageAsync(DeviceSession session, string json, CancellationToken cancellationToken)
    {
        if (!ProtocolCodec.TryParse(json, out var envelope, out _) || envelope is null)
        {
            await session.SendAsync(Error(ErrorCodes.Malformed, "报文不是合法 JSON"), cancellationToken);
            return;
        }

        var problems = ProtocolValidator.Validate(envelope);
        if (problems.Count > 0)
        {
            await session.SendAsync(
                Error(ProtocolValidator.ToErrorCode(problems), string.Join("; ", problems)),
                cancellationToken);
            return;
        }

        switch (envelope.Type)
        {
            case MessageTypes.Hello:
            {
                var body = ProtocolCodec.ReadBody<HelloBody>(envelope);
                if (body is null)
                {
                    await session.SendAsync(Error(ErrorCodes.Malformed, "hello 载荷非法"), cancellationToken);
                    return;
                }

                bool trusted = !_options.RequirePairing || Pairing.IsTrusted(body.DeviceToken);
                session.Bind(body.DeviceId, body.DeviceName, trusted);
                _sessions[session.SessionId] = session;

                await session.SendAsync(Envelope.Create(
                    MessageTypes.HelloOk,
                    new HelloOkBody
                    {
                        SessionId = session.SessionId,
                        PcId = _options.PcId,
                        PcName = _options.PcName,
                        ServerTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        Caps = trusted
                            ? ["control", "ack", "dedupe"]
                            : ["pair-required", "control", "ack"],
                    },
                    _options.PcId,
                    to: body.DeviceId), cancellationToken);

                DeviceConnected?.Invoke(this, session);
                break;
            }

            case MessageTypes.PairRequest:
            {
                var body = ProtocolCodec.ReadBody<PairRequestBody>(envelope);
                if (body is null)
                {
                    await session.SendAsync(Error(ErrorCodes.Malformed, "pair_req 载荷非法"), cancellationToken);
                    return;
                }

                if (Pairing.TryRedeem(body.Token, body.DeviceId, body.DeviceName, out var paired, out var reason))
                {
                    session.Bind(paired.DeviceId, paired.DeviceName, true);
                    await session.SendAsync(Envelope.Create(
                        MessageTypes.PairOk,
                        new PairOkBody
                        {
                            DeviceToken = paired.DeviceToken,
                            PcId = _options.PcId,
                            PcName = _options.PcName,
                        },
                        _options.PcId,
                        to: paired.DeviceId), cancellationToken);
                }
                else
                {
                    await session.SendAsync(Envelope.Create(
                        MessageTypes.PairReject,
                        new PairRejectBody { Reason = reason },
                        _options.PcId,
                        to: session.DeviceId), cancellationToken);
                }

                break;
            }

            case MessageTypes.Scan:
            {
                if (_options.RequirePairing && !session.IsPaired)
                {
                    await session.SendAsync(Error(ErrorCodes.NotPaired, "设备未配对"), cancellationToken);
                    return;
                }
                var body = ProtocolCodec.ReadBody<ScanBody>(envelope);
                if (body is null)
                {
                    await session.SendAsync(Error(ErrorCodes.Malformed, "scan 载荷非法"), cancellationToken);
                    return;
                }

                var ack = await HandleScanAsync(body, cancellationToken);
                await session.SendAsync(Envelope.Create(
                    MessageTypes.ScanAck,
                    ack,
                    _options.PcId,
                    to: session.DeviceId), cancellationToken);
                break;
            }

            case MessageTypes.Ping:
                await session.SendAsync(Envelope.Create(MessageTypes.Pong, new { }, _options.PcId, to: session.DeviceId), cancellationToken);
                break;

            case MessageTypes.Bye:
                await session.CloseAsync("bye");
                break;

            default:
                await session.SendAsync(Error(ErrorCodes.UnsupportedType, $"不支持的 message type：{envelope.Type}"), cancellationToken);
                break;
        }
    }

    internal async Task OnSessionClosedAsync(DeviceSession session)
    {
        _sessions.TryRemove(session.SessionId, out _);
        DeviceDisconnected?.Invoke(this, session);
        await Task.CompletedTask;
    }

    private async Task<ScanAckBody> HandleScanAsync(ScanBody body, CancellationToken cancellationToken)
    {
        if (_ackCache.TryGetValue(body.ScanId, out var cached))
        {
            return cached;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        ScanAckBody ack;

        if (ScanHandler is null)
        {
            ack = new ScanAckBody { ScanId = body.ScanId, Result = AckResults.Queued };
        }
        else
        {
            try
            {
                ack = await ScanHandler(body, cancellationToken);
            }
            catch (Exception exception)
            {
                ack = new ScanAckBody
                {
                    ScanId = body.ScanId,
                    Result = AckResults.Failed,
                    Error = exception.Message,
                };
            }
        }

        ack = ack with
        {
            ElapsedMs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,
        };

        Remember(body.ScanId, ack);
        return ack;
    }

    private void Remember(string scanId, ScanAckBody ack)
    {
        if (_ackCache.TryAdd(scanId, ack))
        {
            _ackOrder.Enqueue(scanId);
        }

        while (_ackOrder.Count > AckCacheCapacity && _ackOrder.TryDequeue(out string? oldest))
        {
            _ackCache.TryRemove(oldest, out _);
        }
    }

    private async Task HandleWebSocketAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync(ProtocolVersion.WebSocketSubProtocol);
        var session = new DeviceSession(socket);

        try
        {
            await ReceiveLoopAsync(session, socket, context.RequestAborted);
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        finally
        {
            await OnSessionClosedAsync(session);
        }
    }

    private async Task ReceiveLoopAsync(DeviceSession session, WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();

        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            ValueWebSocketReceiveResult result =
                await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", cancellationToken);
                break;
            }

            message.Write(buffer, 0, result.Count);
            if (message.Length > MaxMessageBytes)
            {
                await session.SendAsync(Error(ErrorCodes.PayloadTooLarge, "单帧超过 64KB"), cancellationToken);
                await session.CloseAsync("payload-too-large");
                break;
            }

            if (!result.EndOfMessage)
            {
                continue;
            }

            string json = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            message.SetLength(0);
            await HandleMessageAsync(session, json, cancellationToken);
        }
    }

    private Envelope Error(string code, string message)
        => Envelope.Create(MessageTypes.Error, new ErrorBody { Code = code, Message = message }, _options.PcId);

    private int ResolvePort(WebApplication application)
    {
        var feature = application.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        string? address = feature?.Addresses.FirstOrDefault();
        if (address is null)
        {
            return _options.Port;
        }
        address = address.Replace("0.0.0.0", "127.0.0.1", StringComparison.Ordinal)
                         .Replace("[::]", "[::1]", StringComparison.Ordinal)
                         .Replace("*", "127.0.0.1", StringComparison.Ordinal);
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Port : 0;
    }
}
