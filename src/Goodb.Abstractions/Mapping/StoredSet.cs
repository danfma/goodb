using System.ComponentModel;

namespace Goodb.Abstractions.Mapping;

/// <summary>
/// The elements of a <c>Set</c> of values (037) as they are stored, each of them once, in the order first met: two
/// values of one microsecond are one. Generated code calls these.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class StoredSet
{
    /// <summary>The instants of a set.</summary>
    /// <param name="values">UTC or local values.</param>
    /// <returns>The distinct instants.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static DateTime[] Distinct(IReadOnlyCollection<DateTime> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        return [.. values.Select(x => UtcInstant.From(x).Value).Distinct()];
    }

    /// <summary>The times of day of a set.</summary>
    /// <param name="values">The times.</param>
    /// <returns>The distinct times.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static TimeOnly[] Distinct(IReadOnlyCollection<TimeOnly> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        return [.. values.Select(StoredPrecision.TimeOfDay).Distinct()];
    }

    /// <summary>The wall-clock times of a set, which have the stored precision already.</summary>
    /// <param name="values">The wall-clock times.</param>
    /// <returns>The distinct wall-clock times.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static WallClockDateTime[] Distinct(IReadOnlyCollection<WallClockDateTime> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        return [.. values.AsEnumerable().Distinct()];
    }
}
