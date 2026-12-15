using VScan.Protocol;

namespace VScan.Phone.Models;

/// <summary>手机端最近扫码历史（内存态 + 本地 JSON，最多 200 条）。</summary>
public sealed class PhoneHistoryItem
{
    /// <summary>本机模式记录（不是 PC 回执）的 ackResult 标记。</summary>
    public const string LocalAckResult = "local";

    public const string LocalAckText = "已记录（仅本机）";

    /// <summary>从本地历史文件恢复。</summary>
    public PhoneHistoryItem(
        string scanId,
        string title,
        string detail,
        string symbology,
        string fidelity,
        string ackResult,
        string ackText,
        ScanBody? body = null)
    {
        ScanId = scanId;
        Title = title;
        Detail = detail;
        Symbology = symbology;
        Fidelity = fidelity;
        AckResult = ackResult;
        AckText = ackText;
        Body = body;
    }

    public PhoneHistoryItem(ScanBody body)
    {
        ScanId = body.ScanId;
        Symbology = body.Symbology;
        Body = body;

        if (body.Gs1 is { } gs1 && !string.IsNullOrEmpty(gs1.Canonical))
        {
            Title = gs1.Canonical;
            Fidelity = gs1.Fidelity;
        }
        else
        {
            Title = Escape(body.Text);
            Fidelity = body.Gs1?.Fidelity ?? "Failed";
        }

        Detail = BuildDetail(body);
        AckText = "发送中…";
    }

    public string ScanId { get; }

    public string Title { get; }

    public string Detail { get; }

    public string Symbology { get; }

    public string Fidelity { get; }

    public string AckResult { get; set; } = string.Empty;

    public string AckText { get; set; }

    /// <summary>本次扫码的完整协议模型；新记录会持久化，旧记录可能为 null。</summary>
    public ScanBody? Body { get; }

    /// <summary>
    /// 复制到系统剪贴板的内容：优先 GS1 规范串，否则用解码原文，旧记录退回标题。
    /// </summary>
    public string CopyText
    {
        get
        {
            if (Body is null)
            {
                return Title;
            }

            if (!string.IsNullOrWhiteSpace(Body.Gs1?.Canonical))
            {
                return Body.Gs1!.Canonical;
            }

            return string.IsNullOrEmpty(Body.Text) ? Title : Body.Text;
        }
    }

    private static string BuildDetail(ScanBody body)
    {
        DateTimeOffset time = DateTimeOffset.FromUnixTimeMilliseconds(body.ScannedAt).ToLocalTime();
        string udi = string.Empty;
        if (body.Udi is { } u)
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrEmpty(u.Lot))
            {
                parts.Add("批号 " + u.Lot);
            }

            if (!string.IsNullOrEmpty(u.Exp))
            {
                parts.Add("效期 " + u.Exp);
            }

            if (!string.IsNullOrEmpty(u.Ser))
            {
                parts.Add("序列 " + u.Ser);
            }

            if (parts.Count > 0)
            {
                udi = " · " + string.Join(" / ", parts);
            }
        }

        return $"{body.Symbology} · {body.Gs1?.Fidelity ?? "Failed"} · {time:HH:mm:ss}{udi}";
    }

    private static string Escape(string text)
        => text.Replace("\u001D", "␝").Replace("\r", " ").Replace("\n", " ");
}
