using System.Globalization;

namespace VScan.Protocol;

/// <summary>
/// PC 配对二维码里的 URI 载荷：
/// <c>vscan://pair?v=1&amp;host=192.168.1.20&amp;port=47100&amp;code=123456&amp;name=PC</c>。
/// </summary>
/// <remarks>
/// <c>code</c> 仍是 5 分钟、单次有效的 6 位配对码；<c>fp</c> 预留给 TLS 证书指纹绑定。
/// 手机只信任成功解析并通过校验的载荷，普通 QR / 网址不会被当作配对码。
/// </remarks>
public sealed record PairingQrPayload(
    string Host,
    int Port,
    string Code,
    string PcName,
    string? Fingerprint = null)
{
    public const int CurrentVersion = 1;

    public const string SchemeName = "vscan";

    public const string PairHost = "pair";

    public string ToUri()
    {
        var parts = new List<string>(6)
        {
            "v=" + CurrentVersion.ToString(CultureInfo.InvariantCulture),
            "host=" + Uri.EscapeDataString(Host),
            "port=" + Port.ToString(CultureInfo.InvariantCulture),
            "code=" + Uri.EscapeDataString(Code),
        };

        if (!string.IsNullOrEmpty(PcName))
        {
            parts.Add("name=" + Uri.EscapeDataString(PcName));
        }

        if (!string.IsNullOrEmpty(Fingerprint))
        {
            parts.Add("fp=" + Uri.EscapeDataString(Fingerprint));
        }

        return $"{SchemeName}://{PairHost}?{string.Join('&', parts)}";
    }

    public static bool TryParse(string? text, out PairingQrPayload payload)
    {
        payload = null!;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out Uri? uri)
            || !string.Equals(uri.Scheme, SchemeName, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, PairHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Dictionary<string, string> query = ParseQuery(uri.Query);

        if (!query.TryGetValue("v", out string? rawVersion)
            || !int.TryParse(rawVersion, NumberStyles.None, CultureInfo.InvariantCulture, out int version)
            || version != CurrentVersion)
        {
            return false;
        }

        if (!query.TryGetValue("host", out string? host) || string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        host = host.Trim();
        if (host.Length > 253
            || host.Any(char.IsWhiteSpace)
            || host.IndexOfAny(['/', '\\', '?', '#']) >= 0)
        {
            return false;
        }

        if (!query.TryGetValue("port", out string? rawPort)
            || !int.TryParse(rawPort, NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port is < 1 or > 65535)
        {
            return false;
        }

        if (!query.TryGetValue("code", out string? code)
            || code.Length != 6
            || !code.All(char.IsAsciiDigit))
        {
            return false;
        }

        query.TryGetValue("name", out string? name);
        query.TryGetValue("fp", out string? fingerprint);

        string? normalizedFingerprint = null;
        if (!string.IsNullOrWhiteSpace(fingerprint))
        {
            string fp = fingerprint.Trim();
            if (fp.Length != 64 || !fp.All(char.IsAsciiHexDigit))
            {
                return false;
            }

            normalizedFingerprint = fp.ToUpperInvariant();
        }

        payload = new PairingQrPayload(
            host,
            port,
            code,
            string.IsNullOrWhiteSpace(name) ? string.Empty : name.Trim(),
            normalizedFingerprint);
        return true;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (query.StartsWith('?'))
        {
            query = query[1..];
        }

        if (string.IsNullOrEmpty(query))
        {
            return result;
        }

        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int separator = pair.IndexOf('=');
            string rawKey = separator >= 0 ? pair[..separator] : pair;
            string rawValue = separator >= 0 ? pair[(separator + 1)..] : string.Empty;
            string key = Uri.UnescapeDataString(rawKey.Replace('+', ' '));

            if (key.Length == 0)
            {
                continue;
            }

            result[key] = Uri.UnescapeDataString(rawValue.Replace('+', ' '));
        }

        return result;
    }
}
