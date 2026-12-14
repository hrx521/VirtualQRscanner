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
/// 设备白名单持久化的抽象。PC 端用 DPAPI 加密文件实现；测试用内存实现。
/// 实现抛出异常不影响已配对设备在本进程内的信任。
/// </summary>
public interface IPairingStore
{
    IReadOnlyCollection<PairedDevice> Load();

    void Save(IReadOnlyCollection<PairedDevice> devices);
}

/// <summary>
/// 配对与设备白名单。长期设备令牌可通过 <see cref="IPairingStore"/> 持久化；
/// 6 位配对码始终只保存在内存中（5 分钟、单次）。
/// </summary>
public sealed class PairingService
{
    private readonly TimeProvider _clock;
    private readonly IPairingStore? _store;
    private readonly Dictionary<string, DateTimeOffset> _tokens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PairedDevice> _devices = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public PairingService(TimeProvider? clock = null, IPairingStore? store = null)
    {
        _clock = clock ?? TimeProvider.System;
        _store = store;

        if (store is null)
        {
            return;
        }

        try
        {
            IReadOnlyCollection<PairedDevice>? loaded = store.Load();
            if (loaded is null)
            {
                return;
            }

            foreach (PairedDevice device in loaded)
            {
                if (device is null || string.IsNullOrWhiteSpace(device.DeviceToken))
                {
                    continue;
                }

                _devices[device.DeviceToken] = device;
            }
        }
        catch (Exception exception)
        {
            PersistenceFailed?.Invoke(exception);
        }
    }

    /// <summary>加载/保存设备白名单失败时触发；设备仍可在本进程内使用。</summary>
    public event Action<Exception>? PersistenceFailed;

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

        PairedDevice? created = null;
        Exception? persistenceError = null;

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

            created = new PairedDevice(deviceId, deviceName, token, _clock.GetUtcNow());
            _devices[token] = created;
            persistenceError = TrySaveLocked();
        }

        device = created;
        if (persistenceError is not null)
        {
            PersistenceFailed?.Invoke(persistenceError);
        }

        return true;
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
        bool removed;
        Exception? persistenceError = null;

        lock (_gate)
        {
            removed = _devices.Remove(deviceToken);
            if (removed)
            {
                persistenceError = TrySaveLocked();
            }
        }

        if (persistenceError is not null)
        {
            PersistenceFailed?.Invoke(persistenceError);
        }

        return removed;
    }

    /// <summary>调用方必须持有 _gate，确保快照写入顺序与内存状态一致。</summary>
    private Exception? TrySaveLocked()
    {
        if (_store is null)
        {
            return null;
        }

        try
        {
            _store.Save(_devices.Values.ToArray());
            return null;
        }
        catch (Exception exception)
        {
            return exception;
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
