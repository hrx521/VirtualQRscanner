using System.Globalization;
using System.Security.Cryptography;

namespace VScan.Server;

/// <summary>一次性配对令牌（6 位数字，5 分钟有效）。</summary>
public sealed record PairToken(string Code, DateTimeOffset ExpiresAt);

/// <summary>已配对设备。DeviceToken 长期有效，用于后续 hello 认证。</summary>
public sealed record PairedDevice(
    string DeviceId,
    string DeviceName,
    string DeviceToken,
    DateTimeOffset PairedAt);

/// <summary>
/// 配对与设备白名单。内存实现；持久化（JSON/DPAPI）留到 PC 端应用层。
/// </summary>
public sealed class PairingService
{
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, DateTimeOffset> _tokens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PairedDevice> _devices = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public PairingService(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    public TimeSpan TokenLifetime { get; init; } = TimeSpan.FromMinutes(5);

    public IReadOnlyCollection<PairedDevice> Devices
    {
        get
        {
            lock (_gate)
            {
                return _devices.Values.ToArray();
            }
        }
    }

    /// <summary>生成配对码。PC 端把它显示成二维码/短码。</summary>
    public PairToken CreateToken()
    {
        string code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        DateTimeOffset expires = _clock.GetUtcNow() + TokenLifetime;

        lock (_gate)
        {
            PruneExpired();
            _tokens[code] = expires;
        }

        return new PairToken(code, expires);
    }

    /// <summary>核销配对码并登记设备。令牌单次有效。</summary>
    public bool TryRedeem(string code, string deviceId, string deviceName, out PairedDevice device, out string reason)
    {
        device = null!;
        reason = string.Empty;

        if (string.IsNullOrWhiteSpace(deviceId))
        {
            reason = "missing-device-id";
            return false;
        }

        lock (_gate)
        {
            PruneExpired();

            if (!_tokens.Remove(code, out _))
            {
                reason = "E003";
                return false;
            }

            string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');

            device = new PairedDevice(deviceId, deviceName, token, _clock.GetUtcNow());
            _devices[token] = device;
            return true;
        }
    }

    public bool IsTrusted(string? deviceToken)
    {
        if (string.IsNullOrEmpty(deviceToken))
        {
            return false;
        }

        lock (_gate)
        {
            return _devices.ContainsKey(deviceToken);
        }
    }

    public bool Revoke(string deviceToken)
    {
        lock (_gate)
        {
            return _devices.Remove(deviceToken);
        }
    }

    private void PruneExpired()
    {
        DateTimeOffset now = _clock.GetUtcNow();
        foreach (string key in _tokens.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray())
        {
            _tokens.Remove(key);
        }
    }
}
