using System.Globalization;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Exact decimal decomposition of a valid RFC 8259 JSON number into sign, trimmed significant digits, and base-10
/// exponent (089), so SQLite integer and <c>Decimal</c> range/precision checks match PostgreSQL <c>jsonb</c>.
/// </summary>
internal readonly record struct JsonNumber
{
    private const int DecimalMaxScale = 28;
    private const int DecimalMaxDigits = 29;
    private const int LongMaxDigits = 19;

    private JsonNumber(
        bool isZero,
        bool isNegative,
        bool exponentOverflowed,
        string significantDigits,
        long exponent10
    )
    {
        IsZero = isZero;
        IsNegative = isNegative;
        ExponentOverflowed = exponentOverflowed;
        SignificantDigits = significantDigits;
        Exponent10 = exponent10;
    }

    public bool IsZero { get; }

    public bool IsNegative { get; }

    public bool ExponentOverflowed { get; }

    public string SignificantDigits { get; }

    public long Exponent10 { get; }

    public bool TryToInt64(out long value)
    {
        value = 0;

        if (IsZero)
        {
            return true;
        }

        if (ExponentOverflowed || Exponent10 < 0)
        {
            return false;
        }

        if (Exponent10 > LongMaxDigits || SignificantDigits.Length + Exponent10 > LongMaxDigits)
        {
            return false;
        }

        var text = BuildIntegerText();

        return long.TryParse(
            text,
            NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out value
        );
    }

    public bool TryToCanonicalDecimal(out string text)
    {
        text = "0";

        if (IsZero)
        {
            return true;
        }

        if (ExponentOverflowed || Exponent10 < -DecimalMaxScale)
        {
            return false;
        }

        var scale = Exponent10 < 0 ? -Exponent10 : 0L;
        var trailing = Exponent10 > 0 ? Exponent10 : 0L;

        if (trailing > DecimalMaxDigits || SignificantDigits.Length + trailing > DecimalMaxDigits)
        {
            return false;
        }

        var unscaled =
            trailing == 0 ? SignificantDigits : SignificantDigits + new string('0', (int)trailing);

        if (
            !decimal.TryParse(
                unscaled,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var magnitude
            )
        )
        {
            return false;
        }

        var bits = decimal.GetBits(magnitude);
        var constructed = new decimal(bits[0], bits[1], bits[2], IsNegative, (byte)scale);
        text = constructed.ToString(CultureInfo.InvariantCulture);

        return true;
    }

    private string BuildIntegerText()
    {
        var sign = IsNegative ? "-" : string.Empty;
        var zeros = Exponent10 == 0 ? string.Empty : new string('0', (int)Exponent10);

        return sign + SignificantDigits + zeros;
    }

    public static JsonNumber Parse(string raw)
    {
        ArgumentException.ThrowIfNullOrEmpty(raw);

        var isNegative = raw[0] == '-';
        var unsigned = isNegative ? raw.AsSpan(1) : raw.AsSpan();
        var (mantissaLength, rawExponent, exponentOverflowed) = ParseExponent(unsigned);

        var (significant, fractionLength, trailingZeros) = ExtractSignificantDigits(
            unsigned[..mantissaLength]
        );

        if (significant.Length == 0)
        {
            return new JsonNumber(true, false, false, string.Empty, 0);
        }

        if (exponentOverflowed)
        {
            return new JsonNumber(false, isNegative, true, significant, 0);
        }

        var (exp10, adjustedOverflowed) = AdjustExponent(
            rawExponent,
            fractionLength,
            trailingZeros
        );

        return new JsonNumber(false, isNegative, adjustedOverflowed, significant, exp10);
    }

    private static (int MantissaLength, long RawExponent, bool Overflowed) ParseExponent(
        ReadOnlySpan<char> unsigned
    )
    {
        var expIndex = unsigned.IndexOfAny('e', 'E');

        if (expIndex < 0)
        {
            return (unsigned.Length, 0, false);
        }

        var expSpan = unsigned[(expIndex + 1)..];

        var parsed = long.TryParse(
            expSpan,
            NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out var rawExponent
        );

        return (expIndex, rawExponent, !parsed);
    }

    private static (
        string Significant,
        int FractionLength,
        int TrailingZeros
    ) ExtractSignificantDigits(ReadOnlySpan<char> mantissa)
    {
        var dotIndex = mantissa.IndexOf('.');
        var whole = dotIndex >= 0 ? mantissa[..dotIndex] : mantissa;
        var fraction = dotIndex >= 0 ? mantissa[(dotIndex + 1)..] : [];

        var digits = new char[whole.Length + fraction.Length];
        whole.CopyTo(digits);
        fraction.CopyTo(digits.AsSpan(whole.Length));

        var start = 0;

        while (start < digits.Length && digits[start] == '0')
        {
            start++;
        }

        if (start == digits.Length)
        {
            return (string.Empty, fraction.Length, 0);
        }

        var end = digits.Length - 1;

        while (end > start && digits[end] == '0')
        {
            end--;
        }

        var trailingZeros = digits.Length - 1 - end;
        var significant = new string(digits, start, end - start + 1);

        return (significant, fraction.Length, trailingZeros);
    }

    private static (long Exponent10, bool Overflowed) AdjustExponent(
        long rawExponent,
        int fractionLength,
        int trailingZeros
    )
    {
        try
        {
            return (checked(rawExponent - fractionLength + trailingZeros), false);
        }
        catch (OverflowException)
        {
            return (0, true);
        }
    }
}
