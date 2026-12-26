namespace Goodb.Abstractions.Mapping;

/// <summary>
/// The precision of a stored date and time: that of the least precise database, the microsecond. The providers compile
/// this file too.
/// </summary>
internal static class StoredPrecision
{
    // The last microsecond stands for DateTime.MaxValue, which PostgreSQL holds as infinity: cut like any
    // other value, it would no longer match what is stored.
    public static long Ticks(DateTime value) =>
        value.Ticks > DateTime.MaxValue.Ticks - TimeSpan.TicksPerMicrosecond
            ? DateTime.MaxValue.Ticks
            : value.Ticks - (value.Ticks % TimeSpan.TicksPerMicrosecond);

    // A seventh digit would order the text of SQLite after the value it equals on PostgreSQL.
    public static TimeOnly TimeOfDay(TimeOnly time) =>
        new(time.Ticks - (time.Ticks % TimeSpan.TicksPerMicrosecond));
}
