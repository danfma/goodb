using Goodb.Abstractions.Mapping;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// The instant at which the clocks of a place show a date and a time (109), as PostgreSQL takes it. This is not
/// <see cref="TimeZoneInfo.ConvertTimeToUtc(DateTime, TimeZoneInfo)"/>, which throws for a time that the clocks skip, and
/// takes another instant in some zones.
/// </summary>
internal static class PlaceInstant
{
    /// <summary>The instant. The first and the last date give the first and the last one, at any time.</summary>
    public static UtcInstant Of(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        // PostgreSQL holds them as '-infinity' and 'infinity', which no time and no zone moves.
        if (day == DateOnly.MinValue)
        {
            return UtcInstant.FromStored(DateTime.MinValue);
        }

        if (day == DateOnly.MaxValue)
        {
            return UtcInstant.FromStored(DateTime.MaxValue);
        }

        var shown = day.ToDateTime(time, DateTimeKind.Utc);

        // No offset is a day long, so these two are on each side of a change that is near.
        var before = shown - zone.GetUtcOffset(shown.AddDays(-1));
        var after = shown - zone.GetUtcOffset(shown.AddDays(1));
        var beforeShowsIt = Shows(before, shown, zone);
        var afterShowsIt = Shows(after, shown, zone);

        // Skipped where neither shows it, and shown twice where both do.
        if (beforeShowsIt == afterShowsIt)
        {
            return UtcInstant.From(before > after ? before : after);
        }

        return UtcInstant.From(beforeShowsIt ? before : after);
    }

    private static bool Shows(DateTime instant, DateTime shown, TimeZoneInfo zone) =>
        instant + zone.GetUtcOffset(instant) == shown;
}
