using System;
using System.Globalization;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The text of a date and time in the SQL of a constraint.</summary>
internal static class StoredMoment
{
    private const long TicksPerMicrosecond = 10;

    /// <summary>
    /// The text PostgreSQL holds for <paramref name="ticks"/>, to the microsecond. The last one of year 9999 stands for
    /// <see cref="DateTime.MaxValue"/>, which the provider stores as <c>infinity</c>; the SQLite renderers write it
    /// back as the date and time SQLite stores.
    /// </summary>
    public static string Text(long ticks) =>
        ticks > DateTime.MaxValue.Ticks - TicksPerMicrosecond
            ? "infinity"
            : new DateTime(ticks).ToString(
                "yyyy-MM-dd HH:mm:ss.ffffff",
                CultureInfo.InvariantCulture
            );
}
