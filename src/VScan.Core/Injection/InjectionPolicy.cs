using System.Text;
using VScan.Core.Models;

namespace VScan.Core.Injection;

/// <summary>非 UDI 码注入时的文本来源。</summary>
public enum NonUdiTextStrategy
{
    /// <summary>优先使用 GS1 解析出的规范串；不可用时退回解码文本。</summary>
    Canonical = 0,

    /// <summary>直接使用解码后的原文本。</summary>
    RawText = 1,
}

/// <summary>PC 对一次扫码是否注入以及应注入什么文本的决定。</summary>
public sealed record InjectionDecision(
    bool ShouldInject,
    bool IsNonUdi,
    string Text,
    string? SkipReason);

/// <summary>
/// 注入决定策略：
/// 1) 有完整且校验通过的 UDI（GS1 保真为 Exact/Reconstructed 且有 DI + PI）时，
///    沿用旧规则注入 GS1 规范串；
/// 2) 其余码视为“非 UDI”，由开关决定是否注入；文本按配置优先规范串或原文本；
/// 3) 控制字符、GS 分隔符不注入，超长/空文本跳过。
/// </summary>
public static class InjectionPolicy
{
    public const int DefaultMaxTextLength = 1024;

    public static InjectionDecision Decide(
        ScanResult scan,
        bool injectNonUdi,
        NonUdiTextStrategy strategy,
        int maxTextLength = DefaultMaxTextLength)
    {
        ArgumentNullException.ThrowIfNull(scan);
        if (maxTextLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTextLength));
        }

        bool isUdi = scan.Gs1.IsInjectable && scan.Udi.IsComplete;
        if (isUdi && !string.IsNullOrEmpty(scan.Gs1.Canonical))
        {
            return new InjectionDecision(true, false, scan.Gs1.Canonical, null);
        }

        string preferred = strategy == NonUdiTextStrategy.RawText
            ? scan.Code.Text
            : !string.IsNullOrEmpty(scan.Gs1.Canonical)
                ? scan.Gs1.Canonical
                : scan.Code.Text;
        string text = SanitizeText(preferred);

        if (!injectNonUdi)
        {
            return new InjectionDecision(false, true, text, "non-udi-disabled");
        }

        if (text.Length == 0)
        {
            return new InjectionDecision(false, true, string.Empty, "non-udi-empty");
        }

        if (text.Length > maxTextLength)
        {
            return new InjectionDecision(false, true, string.Empty, "non-udi-too-long");
        }

        return new InjectionDecision(true, true, text, null);
    }

    /// <summary>
    /// 去除会触发快捷键/换行的控制字符；CR/LF/Tab 替换为一个空格。
    /// GS(0x1D) 也属于控制字符，因此在非 UDI 原文本策略下会被移除。
    /// </summary>
    public static string SanitizeText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '\r' or '\n' or '\t')
            {
                builder.Append(' ');
            }
            else if (!char.IsControl(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Trim();
    }
}
