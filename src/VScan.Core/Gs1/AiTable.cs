using System.Collections.Frozen;
using System.Text;
using System.Text.Json;

namespace VScan.Core.Gs1;

/// <summary>AI 定义表：按"最长优先"匹配，支持 2/3/4 位 AI。</summary>
public sealed class AiTable
{
    private const string ResourceName = "VScan.Core.Gs1.Resources.gs1-ai-table.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly FrozenDictionary<string, AiDefinition> _byAi;
    private readonly int _maxAiLength;

    private AiTable(IEnumerable<AiDefinition> definitions)
    {
        _byAi = definitions.ToFrozenDictionary(d => d.Ai, StringComparer.Ordinal);
        _maxAiLength = _byAi.Count == 0 ? 2 : _byAi.Keys.Max(k => k.Length);
    }

    /// <summary>内置默认表。</summary>
    public static AiTable Default { get; } = LoadEmbedded();

    public IReadOnlyCollection<AiDefinition> All => _byAi.Values;

    public int Count => _byAi.Count;

    public static AiTable From(IEnumerable<AiDefinition> definitions)
        => new(definitions ?? throw new ArgumentNullException(nameof(definitions)));

    public bool TryGet(string ai, out AiDefinition definition)
        => _byAi.TryGetValue(ai, out definition!);

    /// <summary>在指定位置尝试匹配一个 AI（先 4 位、再 3 位、再 2 位）。</summary>
    public bool TryMatch(ReadOnlySpan<byte> data, int position, out AiDefinition definition)
    {
        definition = null!;
        if (position < 0 || position >= data.Length - 1)
        {
            return false;
        }

        // 先数出连续的 ASCII 数字前缀（最多到最长 AI 长度）。
        int digitCount = 0;
        while (digitCount < _maxAiLength
               && position + digitCount < data.Length
               && data[position + digitCount] is >= (byte)'0' and <= (byte)'9')
        {
            digitCount++;
        }

        for (int length = digitCount; length >= 2; length--)
        {
            string key = Encoding.ASCII.GetString(data.Slice(position, length));
            if (_byAi.TryGetValue(key, out var found))
            {
                definition = found;
                return true;
            }
        }

        return false;
    }

    /// <summary>检查指定位置是否以一个已知 AI 开头（回溯推断用）。</summary>
    public bool StartsWithAi(ReadOnlySpan<byte> data, int position)
        => TryMatch(data, position, out _);

    /// <summary>表自检，返回问题列表；为空表示健康。</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        foreach (var def in _byAi.Values)
        {
            if (def.Ai.Length is < 2 or > 4 || !def.Ai.All(char.IsAsciiDigit))
            {
                errors.Add($"AI 非法：{def.Ai}");
            }

            if (def.Fixed > 0 && def.Max > 0)
            {
                errors.Add($"AI {def.Ai} 同时声明了定长与变长");
            }

            if (def.Fixed == 0 && (def.Max < def.Min || def.Min < 1))
            {
                errors.Add($"AI {def.Ai} 变长范围非法：{def.Min}..{def.Max}");
            }
        }

        return errors;
    }

    private static AiTable LoadEmbedded()
    {
        using var stream = typeof(AiTable).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"AI 表资源缺失：{ResourceName}");
        var definitions = JsonSerializer.Deserialize<List<AiDefinition>>(stream, JsonOptions)
            ?? throw new InvalidOperationException("AI 表反序列化失败");
        return new AiTable(definitions);
    }
}
