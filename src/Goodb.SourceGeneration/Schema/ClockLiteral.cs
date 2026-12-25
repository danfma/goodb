using System;
using System.Globalization;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A <c>Date</c> or a <c>Time</c> written in GoodbQL.</summary>
internal static class ClockLiteral
{
    private const long TicksPerMicrosecond = 10;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static readonly string[] TimeFormats = ["HH:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF"];

    public static bool TryParseDate(string text, out DateTime value) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd", Invariant, DateTimeStyles.None, out value);

    /// <summary>A time of day, cut to the microsecond, which is what both databases hold.</summary>
    public static bool TryParseTime(string text, out long ticks)
    {
        var parsed = DateTime.TryParseExact(
            text,
            TimeFormats,
            Invariant,
            DateTimeStyles.NoCurrentDateDefault,
            out var time
        );

        ticks = time.TimeOfDay.Ticks - (time.TimeOfDay.Ticks % TicksPerMicrosecond);

        return parsed;
    }

    /// <summary>The date in a constraint, as SQLite stores one.</summary>
    public static string DateSql(DateTime value) =>
        "'" + value.ToString("yyyy-MM-dd", Invariant) + "'";

    /// <summary>
    /// The time in a constraint, as SQLite stores one, whose texts it compares: a fraction only when there is one.
    /// </summary>
    public static string TimeSql(long ticks) =>
        "'"
        + new DateTime(ticks).ToString(
            ticks % TimeSpan.TicksPerSecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fffffff",
            Invariant
        )
        + "'";
}
