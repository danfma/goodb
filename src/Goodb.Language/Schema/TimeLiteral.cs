using System;
using System.Globalization;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A <c>Time</c> written in GoodbQL: <c>HH:mm</c>, with optional seconds and fraction.</summary>
internal static class TimeLiteral
{
    private const long TicksPerMicrosecond = 10;

    private static readonly string[] Formats = ["HH:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF"];

    /// <summary>The ticks since midnight, to the microsecond, which is what both databases hold, if the text is a time.</summary>
    public static bool TryParse(string text, out long ticks)
    {
        var isTime = DateTime.TryParseExact(
            text,
            Formats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.NoCurrentDateDefault,
            out var value
        );

        ticks = value.TimeOfDay.Ticks - (value.TimeOfDay.Ticks % TicksPerMicrosecond);

        return isTime && !LiteralHour.IsTwentyFour(text, 0);
    }

    /// <summary>The literal in a constraint. It is standard SQL, which PostgreSQL reads as written; the SQLite renderers drop the type.</summary>
    public static string Sql(long ticks)
    {
        var time = new TimeSpan(ticks);
        var fraction = ticks % TimeSpan.TicksPerSecond == 0 ? string.Empty : @"\.ffffff";

        return $"TIME '{time.ToString(@"hh\:mm\:ss" + fraction, CultureInfo.InvariantCulture)}'";
    }
}
