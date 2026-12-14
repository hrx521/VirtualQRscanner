using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VScan.Server;

namespace VScan.Desktop.Services;

/// <summary>
/// 把长期配对的设备令牌加密保存到 %LOCALAPPDATA%\VScan\pairing.dat。
/// 使用 Windows DPAPI（CurrentUser）；文件被 DPAPI 加密，没有当前 Windows 用户上下文无法解出。
/// 6 位配对码只保存在内存中，不落盘。
/// </summary>
public sealed class DpapiPairingStore : IPairingStore
{
    private const int FormatVersion = 1;

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("VScan.PairingStore.v1");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private readonly string _path;
    private readonly object _gate = new();

    public DpapiPairingStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VScan",
            "pairing.dat");
    }

    public string FilePath => _path;

    /// <summary>最近一次加载异常；null 表示正常。保存异常会先记录再抛给 PairingService。</summary>
    public Exception? LoadError { get; private set; }

    public IReadOnlyCollection<PairedDevice> Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    LoadError = null;
                    return [];
                }

                byte[] protectedBytes = File.ReadAllBytes(_path);
                byte[] json = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
                PairingSnapshot? snapshot = JsonSerializer.Deserialize<PairingSnapshot>(json, JsonOptions);
                LoadError = null;

                if (snapshot is null || snapshot.Version != FormatVersion || snapshot.Devices is null)
                {
                    LoadError = new InvalidDataException("配对文件版本不受支持或内容为空");
                    return [];
                }

                var devices = new List<PairedDevice>(snapshot.Devices.Count);
                foreach (PairingSnapshot.DeviceEntry entry in snapshot.Devices)
                {
                    if (string.IsNullOrWhiteSpace(entry.DeviceId) || string.IsNullOrWhiteSpace(entry.DeviceToken))
                    {
                        continue;
                    }

                    devices.Add(new PairedDevice(
                        entry.DeviceId,
                        entry.DeviceName ?? string.Empty,
                        entry.DeviceToken,
                        entry.PairedAt));
                }

                return devices;
            }
            catch (Exception exception)
            {
                LoadError = exception;
                Trace.WriteLine($"[VScan] 加载配对文件失败: {exception}");
                return [];
            }
        }
    }

    public void Save(IReadOnlyCollection<PairedDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);

        lock (_gate)
        {
            string temp = _path + ".tmp";
            try
            {
                var snapshot = new PairingSnapshot
                {
                    Version = FormatVersion,
                    Devices = [.. devices.Select(device => new PairingSnapshot.DeviceEntry
                    {
                        DeviceId = device.DeviceId,
                        DeviceName = device.DeviceName,
                        DeviceToken = device.DeviceToken,
                        PairedAt = device.PairedAt,
                    })],
                };

                byte[] json = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions);
                byte[] protectedBytes = ProtectedData.Protect(json, Entropy, DataProtectionScope.CurrentUser);

                string? directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllBytes(temp, protectedBytes);
                File.Move(temp, _path, overwrite: true);
                LoadError = null;
            }
            catch (Exception exception)
            {
                LoadError = exception;
                Trace.WriteLine($"[VScan] 保存配对文件失败: {exception}");

                try
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch (IOException)
                {
                    // 清理临时文件失败不应掩盖原始异常。
                }

                throw;
            }
        }
    }

    private sealed class PairingSnapshot
    {
        public int Version { get; init; }

        public List<DeviceEntry>? Devices { get; init; }

        public sealed class DeviceEntry
        {
            public string DeviceId { get; init; } = string.Empty;

            public string? DeviceName { get; init; }

            public string DeviceToken { get; init; } = string.Empty;

            public DateTimeOffset PairedAt { get; init; }
        }
    }
}
