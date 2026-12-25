using System.Globalization;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Whether a <c>jsonb</c> holds a number of a JSON document. It keeps one as a <c>numeric</c>: at most 131072 digits
/// before the point and 16383 after it, once the exponent has moved the point. A zero has no digits before it, and
/// keeps those after it. The exponent itself is limited, whatever the number.
/// </summary>
internal static class JsonbNumber
{
    private const int MaxIntegerDigits = 131072;

    private const int MaxDecimals = 16383;

    private const int MaxExponent = int.MaxValue / 2;

    /// <summary>What an author is told of the limits, in a diagnostic.</summary>
    public static string Limits { get; } =
        string.Format(
            CultureInfo.InvariantCulture,
            "no number with more than {0} digits before the point and {1} after it",
            MaxIntegerDigits,
            MaxDecimals
        );

    /// <summary>
    /// Whether it holds the number of these parts: the digits before the point, those after it, which may be none, and
    /// the exponent with its sign, which may be empty.
    /// </summary>
    public static bool IsHeld(string integer, string fraction, string exponent)
    {
        if (Exponent(exponent) is not { } shift)
        {
            return false;
        }

        if (fraction.Length - shift > MaxDecimals)
        {
            return false;
        }

        return IntegerDigits(integer, fraction) is not { } digits
            || digits + shift <= MaxIntegerDigits;
    }

    // Null beyond the limit, however many digits it is written with.
    private static long? Exponent(string written)
    {
        var magnitude = 0L;

        foreach (var digit in written.TrimStart('+', '-'))
        {
            magnitude = magnitude * 10 + (digit - '0');

            if (magnitude > MaxExponent)
            {
                return null;
            }
        }

        return written.StartsWith("-", System.StringComparison.Ordinal) ? -magnitude : magnitude;
    }

    // Where the first digit that is no zero stands, counted from the point; null for a zero. JSON writes no zero
    // before another digit, so the digits before the point are either "0" or all of them count.
    private static long? IntegerDigits(string integer, string fraction)
    {
        if (integer != "0")
        {
            return integer.Length;
        }

        var zeros = fraction.Length - fraction.TrimStart('0').Length;

        return zeros == fraction.Length ? null : -zeros;
    }
}
