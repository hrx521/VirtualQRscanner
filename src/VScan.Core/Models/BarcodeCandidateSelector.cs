using System.Text;
using VScan.Core.Gs1;
using VScan.Core.Udi;

namespace VScan.Core.Models;

/// <summary>
/// 解码引擎交给领域层的一个候选结果。不同引擎（ML Kit / ZXing.Net）只需填好文本与码制，
/// 后续的字节还原、GS1 解析、UDI 结构化与候选选择由领域层统一完成。
/// </summary>
public sealed record DecodedBarcode
{
    public required string Text { get; init; }

    public required string Symbology { get; init; }

    /// <summary>AIM 码制标识符（例如 ]d2）；解码引擎无法提供时为 null。</summary>
    public string? AimSymbologyId { get; init; }

    /// <summary>解码器明确告知是 GS1 格式（FNC1 首位）时置为 true。</summary>
    public bool Fnc1FirstPosition { get; init; }

    public required string Engine { get; init; }

    public int DecodeMs { get; init; }

    public DateTimeOffset CapturedAt { get; init; } = DateTimeOffset.Now;
}

/// <summary>
/// 在一帧的多个候选码中选出最适合注入 UDI 的一个。
/// </summary>
public static class BarcodeCandidateSelector
{
    /// <summary>
    /// 选择规则：可注入的 GS1 优先；同为可注入时精确优于重建；
    /// 再按 UDI 是否含 DI 与有效 AI 段数量排序；仍并列时保持引擎给出的顺序。
    /// 没有任何候选时返回 null。
    /// </summary>
    public static ScanResult? Select(
        IEnumerable<DecodedBarcode> candidates,
        Gs1Parser? parser = null,
        string? scanId = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        ScanResult? best = null;
        int bestScore = int.MinValue;

        foreach (DecodedBarcode candidate in candidates)
        {
            if (string.IsNullOrEmpty(candidate.Text))
            {
                continue;
            }

            ScanResult result = Create(candidate, parser, scanId);
            int score = Score(result);
            if (score > bestScore)
            {
                best = result;
                bestScore = score;
            }
        }

        return best;
    }

    /// <summary>把一个候选转换成完整的 <see cref="ScanResult"/>。</summary>
    public static ScanResult Create(
        DecodedBarcode candidate,
        Gs1Parser? parser = null,
        string? scanId = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        byte[] bytes = EncodeText(candidate.Text);
        Gs1ParseResult gs1 = (parser ?? Gs1Parser.Default).Parse(bytes);

        // 解码器一般会把 FNC1 转成 0x1D；若首字符是 0x1D、或文本本身已能按 GS1 精确/重建解析，
        // 就认为它属于 GS1 格式。ML Kit 不暴露 AIM，所以这里只能做保守推断。
        bool fnc1 = candidate.Fnc1FirstPosition
            || candidate.Text.Contains('\u001D', StringComparison.Ordinal)
            || gs1.Fidelity is ParseFidelity.Exact or ParseFidelity.Reconstructed;

        var code = new ScanCode
        {
            Symbology = candidate.Symbology,
            AimSymbologyId = candidate.AimSymbologyId,
            RawBytes = bytes,
            Text = candidate.Text,
            Fnc1FirstPosition = fnc1,
            Engine = candidate.Engine,
            DecodeMs = candidate.DecodeMs,
            CapturedAt = candidate.CapturedAt,
        };

        return new ScanResult
        {
            ScanId = scanId ?? Guid.CreateVersion7().ToString("N"),
            Code = code,
            Gs1 = gs1,
            Udi = UdiBuilder.Build(gs1),
            DeviceId = string.Empty,
            ScannedAt = candidate.CapturedAt,
        };
    }

    /// <summary>
    /// 传输契约里的 <c>rawHex</c> 必须与真实扫码枪在 ASCII 模式下输出的字节流一致。
    /// GS1 字符集是 ASCII 子集（含 0x1D），因此文本中所有字符都能用 Latin-1 表示时按 Latin-1 编码；
    /// 只有含中文等非 Latin-1 字符时才退回 UTF-8。
    /// </summary>
    private static byte[] EncodeText(string text)
    {
        bool latin1 = true;
        foreach (char c in text)
        {
            if (c > 0xFF)
            {
                latin1 = false;
                break;
            }
        }

        return latin1 ? Encoding.Latin1.GetBytes(text) : Encoding.UTF8.GetBytes(text);
    }

    private static int Score(ScanResult result)
    {
        int injectable = result.Gs1.IsInjectable ? 1000 : 0;
        int fidelity = result.Gs1.Fidelity switch
        {
            ParseFidelity.Exact => 400,
            ParseFidelity.Reconstructed => 300,
            ParseFidelity.Partial => 200,
            _ => 0,
        };

        int di = string.IsNullOrEmpty(result.Udi.Di) ? 0 : 50;
        int validElements = 0;
        foreach (Gs1Element element in result.Gs1.Elements)
        {
            if (element.IsValid)
            {
                validElements++;
            }
        }

        return injectable + fidelity + di + validElements;
    }
}
