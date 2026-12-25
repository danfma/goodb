using System;
using System.Globalization;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The text of a date and time in the SQL of a constraint.</summary>
internal static class StoredMoment
{
    /// <summary>The text of what is after every date and time.</summary>
    public const string Infinity = "infinity";

    /// <summary>The text of what is before every date and time.</summary>
    public const string NegativeInfinity = "-infinity";

    private const long TicksPerMicrosecond = 10;

    /// <summary>
    /// The text PostgreSQL holds for <paramref name="ticks"/>, to the microsecond. The first one of year 1 stands for
    /// <see cref="DateTime.MinValue"/> and the last one of year 9999 for <see cref="DateTime.MaxValue"/>, which the
    /// provider stores as <c>-infinity</c> and <c>infinity</c>; the SQLite renderers write them back as the date and
    /// time SQLite stores.
    /// </summary>
    public static string Text(long ticks)
    {
        if (ticks < TicksPerMicrosecond)
        {
            return NegativeInfinity;
        }

        return ticks > DateTime.MaxValue.Ticks - TicksPerMicrosecond
            ? Infinity
            : new DateTime(ticks).ToString(
                "yyyy-MM-dd HH:mm:ss.ffffff",
                CultureInfo.InvariantCulture
            );
    }
}
