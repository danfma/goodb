using System.Globalization;
using System.Numerics;
using System.Text;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// A decimal number of any length, computed with as PostgreSQL computes its <c>numeric</c>: sums, differences,
/// products and remainders keep every digit.
/// </summary>
internal readonly record struct ExactDecimal
{
    /// <summary>The decimal places a quotient is rounded to, on both databases (025 FR-007).</summary>
    public const int QuotientScale = 12;

    private const int DecimalDigits = 28;

    // Far beyond what a decimal holds; a longer text written by another tool is refused instead of computed with.
    private const int LongestText = 10_000;

    private const int LargestExponent = 1_000;

    private readonly BigInteger _unscaled;
    private readonly int _scale;

    private ExactDecimal(BigInteger unscaled, int scale)
    {
        _unscaled = unscaled;
        _scale = scale;
    }

    public bool IsZero => _unscaled.IsZero;

    public static ExactDecimal From(long whole) => new(whole, 0);

    /// <summary>Reads a number written as <c>-12.5</c> or <c>1.25e3</c>.</summary>
    public static bool TryParse(ReadOnlySpan<byte> text, out ExactDecimal value)
    {
        value = default;

        if (text.Length > LongestText)
        {
            return false;
        }

        var written = Encoding.UTF8.GetString(text).AsSpan().Trim();
        var mark = written.IndexOfAny('e', 'E');
        var exponent = 0;

        if (
            mark >= 0
            && !int.TryParse(
                written[(mark + 1)..],
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out exponent
            )
        )
        {
            return false;
        }

        if (Math.Abs((long)exponent) > LargestExponent)
        {
            return false;
        }

        var mantissa = mark >= 0 ? written[..mark] : written;
        var point = mantissa.IndexOf('.');
        var fraction = point >= 0 ? mantissa[(point + 1)..] : [];
        var whole = point >= 0 ? mantissa[..point] : mantissa;

        if (
            !BigInteger.TryParse(
                string.Concat(whole, fraction),
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var unscaled
            )
        )
        {
            return false;
        }

        var scale = fraction.Length - exponent;

        value =
            scale >= 0
                ? new ExactDecimal(unscaled, scale)
                : new ExactDecimal(unscaled * PowerOfTen(-scale), 0);

        return true;
    }

    public static ExactDecimal operator +(ExactDecimal left, ExactDecimal right)
    {
        var scale = Math.Max(left._scale, right._scale);

        return new ExactDecimal(left.UnscaledAt(scale) + right.UnscaledAt(scale), scale);
    }

    public static ExactDecimal operator -(ExactDecimal left, ExactDecimal right) => left + -right;

    public static ExactDecimal operator -(ExactDecimal value) =>
        new(-value._unscaled, value._scale);

    public static ExactDecimal operator *(ExactDecimal left, ExactDecimal right) =>
        new(left._unscaled * right._unscaled, left._scale + right._scale);

    /// <summary>The quotient rounded to <see cref="QuotientScale"/> places, half away from zero.</summary>
    public static ExactDecimal operator /(ExactDecimal left, ExactDecimal right)
    {
        var numerator = left._unscaled * PowerOfTen(right._scale + QuotientScale);
        var denominator = right._unscaled * PowerOfTen(left._scale);

        return new ExactDecimal(Quotient(numerator, denominator), QuotientScale);
    }

    /// <summary>The remainder, with the sign of <paramref name="left"/>.</summary>
    public static ExactDecimal operator %(ExactDecimal left, ExactDecimal right)
    {
        var scale = Math.Max(left._scale, right._scale);

        return new ExactDecimal(
            BigInteger.Remainder(left.UnscaledAt(scale), right.UnscaledAt(scale)),
            scale
        );
    }

    /// <summary>
    /// The number rounded, when it has to be, to the 28 digits that a <c>decimal</c> holds, half away from zero.
    /// </summary>
    public ExactDecimal Fitted()
    {
        var whole = BigInteger.Abs(_unscaled) / PowerOfTen(_scale);

        var places = whole.IsZero
            ? DecimalDigits
            : Math.Max(0, DecimalDigits - whole.ToString(CultureInfo.InvariantCulture).Length);

        return _scale > places ? Rounded(this, places) : this;
    }

    /// <summary>Orders two numbers by value, however many places each is written with.</summary>
    public int CompareTo(ExactDecimal other)
    {
        var scale = Math.Max(_scale, other._scale);

        return UnscaledAt(scale).CompareTo(other.UnscaledAt(scale));
    }

    public override string ToString()
    {
        var digits = BigInteger
            .Abs(_unscaled)
            .ToString(CultureInfo.InvariantCulture)
            .PadLeft(_scale + 1, '0');

        var sign = _unscaled.Sign < 0 ? "-" : string.Empty;

        return _scale == 0 ? sign + digits : sign + digits[..^_scale] + "." + digits[^_scale..];
    }

    /// <summary>
    /// Normalized decimal text with trailing fractional zeros removed and <c>-0</c> written as <c>0</c>, so numerically
    /// equal values produce identical strings inside composite distinct keys (087).
    /// </summary>
    public string CanonicalText()
    {
        if (_unscaled.IsZero)
        {
            return "0";
        }

        var unscaled = _unscaled;
        var scale = _scale;

        while (scale > 0)
        {
            var quotient = BigInteger.DivRem(unscaled, 10, out var remainder);

            if (!remainder.IsZero)
            {
                break;
            }

            unscaled = quotient;
            scale--;
        }

        return new ExactDecimal(unscaled, scale).ToString();
    }

    private static ExactDecimal Rounded(ExactDecimal value, int places) =>
        new(Quotient(value._unscaled, PowerOfTen(value._scale - places)), places);

    // The whole quotient, rounded half away from zero.
    private static BigInteger Quotient(BigInteger numerator, BigInteger denominator)
    {
        var quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
        var isHalfOrMore = BigInteger.Abs(remainder) * 2 >= BigInteger.Abs(denominator);

        return isHalfOrMore ? quotient + (numerator.Sign * denominator.Sign) : quotient;
    }

    private BigInteger UnscaledAt(int scale) => _unscaled * PowerOfTen(scale - _scale);

    private static BigInteger PowerOfTen(int exponent) => BigInteger.Pow(10, exponent);
}
