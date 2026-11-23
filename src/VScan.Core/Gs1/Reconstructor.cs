using VScan.Core.Models;

namespace VScan.Core.Gs1;

/// <summary>回溯推断结果。</summary>
internal sealed record ReconstructionResult(bool Covered, bool Ambiguous, int Score, IReadOnlyList<Gs1Element> Elements);

/// <summary>
/// 当输入丢失了 0x1D 分隔符时，按 AI 定长规则做深度优先回溯，
/// 找出"覆盖全部字节且每段都合法"的分段方案，并用启发式评分挑最优：
///
///   +100 每个 AI 段
///   +10  定长段（分段位置无歧义）
///   -400 同一 AI 重复出现（如把批号拆成两个 10）
///   -30×  中间变长段过短（&lt;3 字符），末段不罚
///   +20  首段为 01（UDI 的强特征）
///
/// 只看"段数最多"会被 1 字符的变长段刷分，这正是必须加惩罚的原因。
/// </summary>
internal static class Reconstructor
{
    private const byte Gs = 0x1D;
    private const int MaxDepth = 16;
    private const int MaxSteps = 50_000;

    private static readonly System.Text.UTF8Encoding Utf8Strict = new(false, true);

    public static int ScoreOf(IReadOnlyList<Gs1Element> elements, AiTable table)
    {
        int score = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < elements.Count; i++)
        {
            var element = elements[i];
            score += 100;

            if (element.FixedLength)
            {
                score += 10;
            }

            if (!seen.Add(element.Ai)
                && !(table.TryGet(element.Ai, out var definition) && definition.Repeatable))
            {
                score -= 400;
            }

            if (!element.FixedLength && element.Value.Length < 3)
            {
                // 1–2 字符的变长段几乎必然是"切错了"，惩罚要大于多切一段的收益。
                score -= 110 * (3 - element.Value.Length);
            }
        }

        if (elements.Count > 0 && elements[0].Ai == "01")
        {
            score += 20;
        }

        return score;
    }

    public static ReconstructionResult Try(ReadOnlySpan<byte> data, AiTable table)
    {
        var buffer = data.ToArray();
        var path = new List<Gs1Element>();
        Gs1Element[]? bestPath = null;
        int bestScore = int.MinValue;
        bool ambiguous = false;
        int steps = 0;

        void Walk(int position)
        {
            if (++steps > MaxSteps)
            {
                return;
            }

            if (position >= buffer.Length)
            {
                int score = ScoreOf(path, table);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPath = [.. path];
                    ambiguous = false;
                }
                else if (score == bestScore && !SameSegments(bestPath, path))
                {
                    ambiguous = true;
                }

                return;
            }

            if (path.Count >= MaxDepth)
            {
                return;
            }

            if (buffer[position] == Gs)
            {
                Walk(position + 1);
                return;
            }

            if (!table.TryMatch(buffer, position, out var ai))
            {
                return;
            }

            int valueStart = position + ai.Ai.Length;

            if (ai.IsFixedLength)
            {
                int valueEnd = valueStart + ai.Fixed;
                if (valueEnd > buffer.Length)
                {
                    return;
                }

                var fixedElement = Build(ai, buffer, valueStart, valueEnd, terminatedByGs: false);
                if (fixedElement is null)
                {
                    return;
                }

                path.Add(fixedElement);
                Walk(valueEnd);
                path.RemoveAt(path.Count - 1);
                return;
            }

            for (int length = ai.Min; length <= ai.Max && valueStart + length <= buffer.Length; length++)
            {
                int valueEnd = valueStart + length;
                bool separated = valueEnd < buffer.Length && buffer[valueEnd] == Gs;
                int next = separated ? valueEnd + 1 : valueEnd;

                if (!separated && next < buffer.Length && !table.TryMatch(buffer, next, out _))
                {
                    continue;
                }

                var variableElement = Build(ai, buffer, valueStart, valueEnd, separated);
                if (variableElement is null)
                {
                    continue;
                }

                path.Add(variableElement);
                Walk(next);
                path.RemoveAt(path.Count - 1);
            }
        }

        Walk(0);

        return bestPath is null
            ? new ReconstructionResult(false, false, 0, [])
            : new ReconstructionResult(true, ambiguous, bestScore, bestPath);
    }

    private static bool SameSegments(Gs1Element[]? left, List<Gs1Element> right)
    {
        if (left is null || left.Length != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (left[i].Ai != right[i].Ai || left[i].Value != right[i].Value)
            {
                return false;
            }
        }

        return true;
    }

    private static Gs1Element? Build(AiDefinition ai, byte[] buffer, int valueStart, int valueEnd, bool terminatedByGs)
    {
        if (valueEnd <= valueStart)
        {
            return null;
        }

        string value;
        try
        {
            value = Utf8Strict.GetString(buffer, valueStart, valueEnd - valueStart);
        }
        catch (System.Text.DecoderFallbackException)
        {
            value = System.Text.Encoding.Latin1.GetString(buffer, valueStart, valueEnd - valueStart);
        }

        if (value.Any(char.IsControl))
        {
            return null;
        }

        bool lengthOk = ai.IsFixedLength
            ? value.Length == ai.Fixed
            : value.Length >= ai.Min && value.Length <= ai.Max;

        if (!lengthOk || !Gs1Validators.Validate(ai.Validator, value, out _))
        {
            return null;
        }

        return new Gs1Element(ai.Ai, value, valueStart, valueEnd - valueStart, ai.IsFixedLength, terminatedByGs, true, null);
    }
}
