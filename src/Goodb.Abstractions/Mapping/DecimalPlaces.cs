using System.ComponentModel;

namespace Goodb.Abstractions.Mapping;

/// <summary>
/// The digits after the point that a column holds. PostgreSQL rounds what is written to a <c>numeric(p, s)</c> without
/// saying so, so that generated code refuses a value of more digits before anything is sent. Generated code calls these.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class DecimalPlaces
{
    /// <summary>The value, when it has no more than <paramref name="places"/> digits after the point.</summary>
    /// <param name="value">The value that is written.</param>
    /// <param name="places">The digits that the column holds; zeros at the end of a value do not count.</param>
    /// <param name="member">The member that is written, as <c>Entity.member</c>.</param>
    /// <param name="size">The type of the column or of the member, such as <c>Decimal(18, 2)</c>.</param>
    /// <exception cref="ArgumentException">It has more digits, and the database would round them.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static decimal Within(decimal value, int places, string member, string size) =>
        value.Scale <= places || decimal.Round(value, places) == value
            ? value
            : throw Refused(value, places, member, size);

    /// <inheritdoc cref="Within(decimal, int, string, string)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static decimal? Within(decimal? value, int places, string member, string size) =>
        value is { } present ? Within(present, places, member, size) : null;

    // The value is not said, as no message says one.
    private static ArgumentException Refused(
        decimal value,
        int places,
        string member,
        string size
    ) =>
        new(
            $"{member} is {size}, which holds {places} digits after the point, and the value has "
                + $"{Digits(value)}: round it first."
        );

    // Those that are left once the zeros at the end are gone.
    private static int Digits(decimal value)
    {
        var places = value.Scale;

        while (places > 0 && decimal.Round(value, places - 1) == value)
        {
            places--;
        }

        return places;
    }
}
