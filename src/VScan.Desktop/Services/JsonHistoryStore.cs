using System.Diagnostics;
using System.Text.Json;
using VScan.Desktop.Models;

namespace VScan.Desktop.Services;

/// <summary>
/// 基础历史持久化：把最近 200 条扫码历史保存为
/// <c>%LOCALAPPDATA%\VScan\history.json</c>。写入采用临时文件 + 原子替换；
/// 加载/保存失败不打断扫码，只在 LastError/Trace 中留痕。
/// </summary>
public sealed class JsonHistoryStore : IHistoryStore
{
    public const int MaxEntries = 200;

    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private readonly string _path;
    private readonly object _gate = new();

    public JsonHistoryStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VScan",
            "history.json");
    }

    public string FilePath => _path;

    public Exception? LastError { get; private set; }

    public IReadOnlyList<ScanHistoryItem> Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    LastError = null;
                    return [];
                }

                byte[] json = File.ReadAllBytes(_path);
                HistorySnapshot? snapshot = JsonSerializer.Deserialize<HistorySnapshot>(json, JsonOptions);
                if (snapshot is null || snapshot.Version != FormatVersion || snapshot.Items is null)
                {
                    LastError = new InvalidDataException("历史文件版本不受支持或内容为空");
                    return [];
                }

                var items = new List<ScanHistoryItem>(Math.Min(snapshot.Items.Count, MaxEntries));
                foreach (HistorySnapshot.Entry entry in snapshot.Items.Take(MaxEntries))
                {
                    items.Add(new ScanHistoryItem
                    {
                        Time = entry.Time ?? string.Empty,
                        Canonical = entry.Canonical ?? string.Empty,
                        Result = entry.Result ?? string.Empty,
                        Lot = entry.Lot ?? string.Empty,
                        Exp = entry.Exp ?? string.Empty,
                        RawHex = entry.RawHex ?? string.Empty,
                        Process = entry.Process ?? string.Empty,
                        Device = entry.Device ?? string.Empty,
                    });
                }

                LastError = null;
                return items;
            }
            catch (Exception exception)
            {
                LastError = exception;
                Trace.WriteLine($"[VScan] 加载历史文件失败: {exception}");
                return [];
            }
        }
    }

    public void Save(IReadOnlyList<ScanHistoryItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        lock (_gate)
        {
            string temp = _path + ".tmp";
            try
            {
                var snapshot = new HistorySnapshot
                {
                    Version = FormatVersion,
                    Items = [.. items.Take(MaxEntries).Select(item => new HistorySnapshot.Entry
                    {
                        Time = item.Time,
                        Canonical = item.Canonical,
                        Result = item.Result,
                        Lot = item.Lot,
                        Exp = item.Exp,
                        RawHex = item.RawHex,
                        Process = item.Process,
                        Device = item.Device,
                    })],
                };

                byte[] json = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions);
                string? directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllBytes(temp, json);
                File.Move(temp, _path, overwrite: true);
                LastError = null;
            }
            catch (Exception exception)
            {
                LastError = exception;
                Trace.WriteLine($"[VScan] 保存历史文件失败: {exception}");
                try
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch (Exception)
                {
                    // 清理临时文件失败不应影响调用方。
                }
            }
        }
    }

    private sealed class HistorySnapshot
    {
        public int Version { get; init; }

        public List<Entry>? Items { get; init; }

        public sealed class Entry
        {
            public string? Time { get; init; }

            public string? Canonical { get; init; }

            public string? Result { get; init; }

            public string? Lot { get; init; }

            public string? Exp { get; init; }

            public string? RawHex { get; init; }

            public string? Process { get; init; }

            public string? Device { get; init; }
        }
    }
}
