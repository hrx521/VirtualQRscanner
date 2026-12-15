using System.Diagnostics;
using System.Text.Json;
using VScan.Phone.Models;
using VScan.Protocol;

namespace VScan.Phone.Services;

/// <summary>
/// 手机端基础历史持久化：应用私有目录下 history.json，最多 200 条。
/// 写入使用临时文件原子替换；读写异常不打断扫码。
/// </summary>
public sealed class PhoneHistoryStore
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

    public PhoneHistoryStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _path = Path.Combine(directory, "history.json");
    }

    public string FilePath => _path;

    public Exception? LastError { get; private set; }

    public IReadOnlyList<PhoneHistoryItem> Load()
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

                var items = new List<PhoneHistoryItem>(Math.Min(snapshot.Items.Count, MaxEntries));
                foreach (HistorySnapshot.Entry entry in snapshot.Items.Take(MaxEntries))
                {
                    string ackResult = entry.AckResult ?? string.Empty;
                    string ackText = entry.AckText ?? string.Empty;

                    // 上次进程退出时仍未收到回执的条目不再有 ScanClient 在等待，不能显示成“发送中”。
                    if (string.IsNullOrEmpty(ackResult))
                    {
                        ackResult = "unknown";
                        ackText = "未确认（应用已重启）";
                    }

                    items.Add(new PhoneHistoryItem(
                        entry.ScanId ?? string.Empty,
                        entry.Title ?? string.Empty,
                        entry.Detail ?? string.Empty,
                        entry.Symbology ?? string.Empty,
                        entry.Fidelity ?? string.Empty,
                        ackResult,
                        ackText,
                        entry.Body));
                }

                LastError = null;
                return items;
            }
            catch (Exception exception)
            {
                LastError = exception;
                Trace.WriteLine($"[VScan] 加载手机历史文件失败: {exception}");
                return [];
            }
        }
    }

    public void Save(IReadOnlyList<PhoneHistoryItem> items)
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
                        ScanId = item.ScanId,
                        Title = item.Title,
                        Detail = item.Detail,
                        Symbology = item.Symbology,
                        Fidelity = item.Fidelity,
                        AckResult = item.AckResult,
                        AckText = item.AckText,
                        Body = item.Body,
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
                Trace.WriteLine($"[VScan] 保存手机历史文件失败: {exception}");
                try
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch (Exception)
                {
                    // 清理临时文件失败不应影响扫码。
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
            public string? ScanId { get; init; }

            public string? Title { get; init; }

            public string? Detail { get; init; }

            public string? Symbology { get; init; }

            public string? Fidelity { get; init; }

            public string? AckResult { get; init; }

            public string? AckText { get; init; }

            public ScanBody? Body { get; init; }
        }
    }
}
