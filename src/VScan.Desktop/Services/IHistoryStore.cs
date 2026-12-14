using VScan.Desktop.Models;

namespace VScan.Desktop.Services;

/// <summary>PC 端扫码历史持久化抽象。</summary>
public interface IHistoryStore
{
    IReadOnlyList<ScanHistoryItem> Load();

    void Save(IReadOnlyList<ScanHistoryItem> items);
}
