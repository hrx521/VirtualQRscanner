namespace VScan.Core.Gs1;

/// <summary>GS1 字段级校验：字符集、校验位、日期。</summary>
public static class Gs1Validators
{
    /// <summary>是否全部为 ASCII 数字。</summary>
    public static bool IsAllDigits(string? value)
        => !string.IsNullOrEmpty(value) && value.All(char.IsAsciiDigit);

    /// <summary>GS1 mod-10 校验位（GTIN/GLN/GIAI/GSRN 通用）。</summary>
    public static bool HasValidCheckDigit(string? digits)
    {
        if (string.IsNullOrEmpty(digits) || digits.Length < 2 || !IsAllDigits(digits))
        {
            return false;
        }

        int sum = 0;
        int weight = 3;
        for (int i = digits.Length - 2; i >= 0; i--)
        {
            sum += (digits[i] - '0') * weight;
            weight = 4 - weight;
        }

        int expected = (10 - (sum % 10)) % 10;
        return expected == digits[^1] - '0';
    }

    /// <summary>解析 YYMMDD。DD=00 表示当月最后一天；两位年份按 20YY 解释。</summary>
    public static DateOnly? ParseDate6(string? value)
    {
        if (value is null || value.Length != 6 || !IsAllDigits(value))
        {
            return null;
        }

        int year = 2000 + int.Parse(value[..2]);
        int month = int.Parse(value[2..4]);
        int day = int.Parse(value[4..6]);
        if (month is < 1 or > 12)
        {
            return null;
        }

        int lastDay = DateTime.DaysInMonth(year, month);
        if (day == 0)
        {
            day = lastDay;
        }

        return day > lastDay ? null : new DateOnly(year, month, day);
    }

    /// <summary>解析 YYMMDDHHMM（AI 7003）。</summary>
    public static DateTime? ParseDateTime10(string? value)
    {
        if (value is null || value.Length != 10 || !IsAllDigits(value))
        {
            return null;
        }

        int hour = int.Parse(value[6..8]);
        int minute = int.Parse(value[8..10]);
        if (hour > 23 || minute > 59)
        {
            return null;
        }

        var date = ParseDate6(value[..6]);
        return date?.ToDateTime(new TimeOnly(hour, minute));
    }

    /// <summary>按 AI 定义执行校验。</summary>
    public static bool Validate(string? validator, string value, out string? error)
    {
        error = null;

        if (value.Length == 0)
        {
            error = "empty";
            return false;
        }

        if (value.Any(char.IsControl))
        {
            error = "control-char";
            return false;
        }

        switch (validator)
        {
            case null or "" or "none":
                return true;

            case "numeric":
                if (!IsAllDigits(value))
                {
                    error = "not-numeric";
                    return false;
                }

                return true;

            case "gtin14":
                return CheckFixedNumeric(value, 14, out error);

            case "gln13":
                return CheckFixedNumeric(value, 13, out error);

            case "giai18":
                return CheckFixedNumeric(value, 18, out error);

            case "gsrn18":
                return CheckFixedNumeric(value, 18, out error);

            case "date6":
                if (ParseDate6(value) is null)
                {
                    error = "date-invalid";
                    return false;
                }

                return true;

            case "datetime10":
                if (ParseDateTime10(value) is null)
                {
                    error = "datetime-invalid";
                    return false;
                }

                return true;

            default:
                return true;
        }
    }

    private static bool CheckFixedNumeric(string value, int length, out string? error)
    {
        error = null;
        if (value.Length != length || !IsAllDigits(value))
        {
            error = "format";
            return false;
        }

        if (!HasValidCheckDigit(value))
        {
            error = "check-digit";
            return false;
        }

        return true;
    }
}
