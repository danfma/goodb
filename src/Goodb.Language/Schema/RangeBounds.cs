using System.Globalization;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Which of the two bounds of a <c>@range</c> is over the other, by what each one says and not by how it is written. The
/// type of the member is not asked: each way of writing a date or a time is read by its own literal alone.
/// </summary>
internal static class RangeBounds
{
    /// <summary>
    /// Whether the least is over the most, so that no value is within them. False where they are not two values of one
    /// kind, which is for the other checks to tell.
    /// </summary>
    public static bool AreReversed(string least, string most) =>
        (Numbers(least, most) ?? Moments(least, most)) > 0;

    // Decimals keep the digits that a double loses, and doubles reach the exponents that a decimal does not.
    private static int? Numbers(string least, string most)
    {
        if (
            DecimalLiteral.TryParse(least, out var low)
            && DecimalLiteral.TryParse(most, out var high)
            && low != high
        )
        {
            return low.CompareTo(high);
        }

        return Real(least) is { } first && Real(most) is { } second
            ? first.CompareTo(second)
            : null;
    }

    private static double? Real(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static int? Moments(string least, string most)
    {
        if (
            InstantLiteral.TryParse(least, out var instant)
            && InstantLiteral.TryParse(most, out var later)
        )
        {
            return instant.CompareTo(later);
        }

        if (
            LocalDateTimeLiteral.TryParse(least, out var local)
            && LocalDateTimeLiteral.TryParse(most, out var next)
        )
        {
            return local.CompareTo(next);
        }

        if (DateLiteral.TryParse(least, out var day) && DateLiteral.TryParse(most, out var after))
        {
            return day.CompareTo(after);
        }

        return TimeLiteral.TryParse(least, out var time) && TimeLiteral.TryParse(most, out var last)
            ? time.CompareTo(last)
            : null;
    }
}
