namespace VScan.Protocol;

/// <summary>信封与载荷的静态校验。校验失败返回问题列表，调用方决定丢弃还是回 E005。</summary>
public static class ProtocolValidator
{
    public const int MaxTextLength = 4096;
    public const int MaxRawHexLength = 16384;
    public const int MaxIdLength = 64;

    public static IReadOnlyList<string> Validate(Envelope? envelope)
    {
        var errors = new List<string>();

        if (envelope is null)
        {
            errors.Add("null-envelope");
            return errors;
        }

        if (envelope.V != ProtocolVersion.Current)
        {
            errors.Add($"unsupported-version:{envelope.V}");
        }

        if (!MessageTypes.All.Contains(envelope.Type))
        {
            errors.Add($"unsupported-type:{envelope.Type}");
        }

        if (string.IsNullOrWhiteSpace(envelope.Id) || envelope.Id.Length > MaxIdLength)
        {
            errors.Add("bad-id");
        }

        if (string.IsNullOrWhiteSpace(envelope.From) || envelope.From.Length > MaxIdLength)
        {
            errors.Add("bad-from");
        }

        if (envelope.Type == MessageTypes.Scan)
        {
            var body = ProtocolCodec.ReadBody<ScanBody>(envelope);
            if (body is null)
            {
                errors.Add("bad-scan-body");
            }
            else
            {
                errors.AddRange(ValidateScan(body));
            }
        }

        if (envelope.Type == MessageTypes.PairRequest)
        {
            var body = ProtocolCodec.ReadBody<PairRequestBody>(envelope);
            if (body is null || string.IsNullOrWhiteSpace(body.Token) || body.Token.Length > 64)
            {
                errors.Add("bad-pair-token");
            }
        }

        return errors;
    }

    /// <summary>把校验问题映射为协议错误码（决定回 E001/E006/E007/E005）。</summary>
    public static string ToErrorCode(IReadOnlyList<string> problems)
    {
        if (problems.Count == 0)
        {
            return string.Empty;
        }

        string first = problems[0];

        if (first.StartsWith("unsupported-version", StringComparison.Ordinal))
        {
            return ErrorCodes.VersionMismatch;
        }

        if (first.StartsWith("unsupported-type", StringComparison.Ordinal))
        {
            return ErrorCodes.UnsupportedType;
        }

        if (first.Contains("too-long", StringComparison.Ordinal))
        {
            return ErrorCodes.PayloadTooLarge;
        }

        return ErrorCodes.Malformed;
    }

    public static IReadOnlyList<string> ValidateScan(ScanBody body)    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(body.ScanId))
        {
            errors.Add("missing-scan-id");
        }

        if (string.IsNullOrWhiteSpace(body.Symbology))
        {
            errors.Add("missing-symbology");
        }

        if (body.Text.Length > MaxTextLength)
        {
            errors.Add("text-too-long");
        }

        if (body.RawHex.Length > MaxRawHexLength)
        {
            errors.Add("rawhex-too-long");
        }

        if (body.RawHex.Length % 2 != 0 || body.RawHex.Any(c => !Uri.IsHexDigit(c)))
        {
            errors.Add("rawhex-not-hex");
        }

        return errors;
    }
}
