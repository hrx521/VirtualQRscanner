using System.Text;
using VScan.Core.Models;

namespace VScan.Core.Gs1;

/// <summary>
/// GS1 裸字节解析器。
///
/// 设计目标：
/// 1. 与 UdiScannerDemo.Gs1UdiParser 输出逐字符一致的 (AI)value 规范串；
/// 2. 修掉"未知 AI 丢弃后续字段""不校验""变长字段吞尾"等缺陷；
/// 3. 输入丢失 0x1D 时，可用回溯推断恢复分段，并明确标注 Reconstructed。
///
/// 约定：解析器从不抛异常，失败一律通过 ParseFidelity + Warnings 表达。
/// </summary>
public sealed class Gs1Parser
{
    private const byte Gs = 0x1D;

    private static readonly UTF8Encoding Utf8Strict = new(false, true);

    private readonly AiTable _table;

    public Gs1Parser(AiTable? table = null) => _table = table ?? AiTable.Default;

    public static Gs1Parser Default { get; } = new();

    public Gs1ParseResult Parse(string text, Gs1ParseOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Parse(Encoding.UTF8.GetBytes(text), options);
    }

    public Gs1ParseResult Parse(byte[] frame, Gs1ParseOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return Parse(frame.AsSpan(), options);
    }

    public Gs1ParseResult Parse(ReadOnlySpan<byte> frame, Gs1ParseOptions? options = null)
    {
        options ??= Gs1ParseOptions.Default;
        var warnings = new List<ParseWarning>();

        int start = SkipLeadingNoise(frame);
        var body = frame[start..];

        if (body.IsEmpty)
        {
            return new Gs1ParseResult
            {
                Elements = [],
                Fidelity = ParseFidelity.Failed,
                Canonical = string.Empty,
                RawText = string.Empty,
                Warnings = [new ParseWarning("empty", "输入为空")],
            };
        }

        if (LooksBracketed(body))
        {
            return ParseBracketed(body, warnings);
        }

        string? aim = null;
        if (body.Length >= 3 && body[0] == (byte)']' && char.IsAsciiLetter((char)body[1]) && char.IsAsciiDigit((char)body[2]))
        {
            aim = Encoding.ASCII.GetString(body[..3]);
            body = body[3..];
        }

        bool hasGs = body.IndexOf(Gs) >= 0;
        var elements = new List<Gs1Element>();
        bool truncated = false;
        bool unknownAi = false;
        int position = 0;

        while (position < body.Length)
        {
            if (body[position] == Gs)
            {
                position++;
                continue;
            }

            if (elements.Count >= options.MaxElements)
            {
                warnings.Add(new ParseWarning("too-many-elements", $"超过 {options.MaxElements} 个 AI 段，停止解析", position));
                truncated = true;
                break;
            }

            if (!_table.TryMatch(body, position, out var ai))
            {
                warnings.Add(new ParseWarning("unknown-ai", "未知或非法的 AI", position));
                unknownAi = true;
                if (options.StrictMode)
                {
                    break;
                }

                position++;
                continue;
            }

            int valueStart = position + ai.Ai.Length;

            if (ai.IsFixedLength)
            {
                int valueEnd = valueStart + ai.Fixed;
                if (valueEnd > body.Length)
                {
                    warnings.Add(new ParseWarning("truncated", $"AI ({ai.Ai}) 值长度不足", position));
                    truncated = true;
                    break;
                }

                var fixedElement = BuildElement(ai, body, valueStart, valueEnd, terminatedByGs: false);
                elements.Add(fixedElement);
                if (!fixedElement.IsValid)
                {
                    warnings.Add(new ParseWarning("invalid-value", $"AI ({ai.Ai}) 值不合法：{fixedElement.Error}", valueStart));
                }

                position = valueEnd;
                continue;
            }

            int scan = valueStart;
            while (scan < body.Length && body[scan] != Gs)
            {
                scan++;
            }

            var element = BuildElement(ai, body, valueStart, scan, terminatedByGs: scan < body.Length);
            elements.Add(element);
            if (!element.IsValid)
            {
                warnings.Add(new ParseWarning("invalid-value", $"AI ({ai.Ai}) 值不合法：{element.Error}", valueStart));
            }

            position = scan < body.Length ? scan + 1 : scan;
        }

        var fidelity = ComputeFidelity(truncated || unknownAi, elements, options);

        if (options.AllowReconstruction
            && !hasGs
            && !truncated
            && elements.Count > 0
            && elements.Exists(e => !e.FixedLength))
        {
            var reconstructed = Reconstructor.Try(body, _table);
            if (reconstructed.Covered
                && reconstructed.Score > Reconstructor.ScoreOf(elements, _table))
            {
                elements = [.. reconstructed.Elements];
                fidelity = ParseFidelity.Reconstructed;
                warnings.Add(new ParseWarning("reconstructed", "输入缺少 GS 分隔符，已按 AI 定长规则回溯推断分段"));
                if (reconstructed.Ambiguous)
                {
                    warnings.Add(new ParseWarning("ambiguous-segmentation", "存在多种等价分段，已选择 AI 段数最多的一种"));
                }
            }
        }

        return new Gs1ParseResult
        {
            Elements = elements,
            Fidelity = fidelity,
            Canonical = string.Concat(elements.Select(e => e.ToCanonical())),
            RawText = Decode(body),
            Warnings = warnings,
            AimSymbologyId = aim,
            HasGroupSeparator = hasGs,
        };
    }

    private Gs1ParseResult ParseBracketed(ReadOnlySpan<byte> body, List<ParseWarning> warnings)
    {
        var elements = new List<Gs1Element>();
        bool partial = false;
        int position = 0;

        while (position < body.Length)
        {
            if (body[position] != (byte)'(')
            {
                warnings.Add(new ParseWarning("bracket-format", "括号格式中出现非 '(' 字符", position));
                partial = true;
                break;
            }

            int closeRel = body[(position + 1)..].IndexOf((byte)')');
            if (closeRel < 0)
            {
                warnings.Add(new ParseWarning("bracket-format", "括号未闭合", position));
                partial = true;
                break;
            }

            int close = position + 1 + closeRel;
            string aiKey = Encoding.ASCII.GetString(body.Slice(position + 1, close - position - 1));
            int valueStart = close + 1;
            int nextRel = body[valueStart..].IndexOf((byte)'(');
            int valueEnd = nextRel < 0 ? body.Length : valueStart + nextRel;

            bool known = _table.TryGet(aiKey, out var definition);
            string value = Decode(body[valueStart..valueEnd]);
            bool valid = known && Gs1Validators.Validate(definition.Validator, value, out _);

            if (!known)
            {
                warnings.Add(new ParseWarning("unknown-ai", $"未知 AI：{aiKey}", position));
                partial = true;
            }

            elements.Add(new Gs1Element(
                aiKey,
                value,
                valueStart,
                valueEnd - valueStart,
                definition?.IsFixedLength ?? false,
                TerminatedByGs: false,
                valid,
                known ? null : "unknown-ai"));

            position = valueEnd;
        }

        return new Gs1ParseResult
        {
            Elements = elements,
            Fidelity = partial ? ParseFidelity.Partial : ParseFidelity.Exact,
            Canonical = string.Concat(elements.Select(e => e.ToCanonical())),
            RawText = Decode(body),
            Warnings = warnings,
            HasGroupSeparator = false,
        };
    }

    private static ParseFidelity ComputeFidelity(bool structuralProblem, List<Gs1Element> elements, Gs1ParseOptions options)
    {
        if (structuralProblem)
        {
            return elements.Count == 0 ? ParseFidelity.Failed : ParseFidelity.Partial;
        }

        if (options.TreatInvalidAsPartial && elements.Exists(e => !e.IsValid))
        {
            return ParseFidelity.Partial;
        }

        return ParseFidelity.Exact;
    }

    private static Gs1Element BuildElement(
        AiDefinition ai,
        ReadOnlySpan<byte> data,
        int valueStart,
        int valueEnd,
        bool terminatedByGs)
    {
        string value = Decode(data[valueStart..valueEnd]);
        bool valueOk = Gs1Validators.Validate(ai.Validator, value, out string? error);

        bool lengthOk = ai.IsFixedLength
            ? value.Length == ai.Fixed
            : value.Length >= ai.Min && value.Length <= ai.Max;

        if (!lengthOk && error is null)
        {
            error = $"length:{value.Length}";
        }

        bool valid = valueOk && lengthOk;
        return new Gs1Element(
            ai.Ai,
            value,
            valueStart,
            valueEnd - valueStart,
            ai.IsFixedLength,
            terminatedByGs,
            valid,
            valid ? null : error);
    }

    private static int SkipLeadingNoise(ReadOnlySpan<byte> frame)
    {
        int index = 0;
        while (index < frame.Length && frame[index] is 0x00 or 0x0A or 0x0D)
        {
            index++;
        }

        return index;
    }

    private static bool LooksBracketed(ReadOnlySpan<byte> data)
        => data.IndexOf((byte)'(') >= 0 && data.IndexOf((byte)')') >= 0;

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        try
        {
            return Utf8Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }
}
