using System;
using System.Globalization;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A <c>LocalDateTime</c> written in GoodbQL: ISO 8601 date and time without an offset.</summary>
internal static class LocalDateTimeLiteral
{
    private static readonly string[] Formats =
    [
        "yyyy-MM-dd'T'HH:mm",
        "yyyy-MM-dd'T'HH:mm:ss",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF",
    ];

    /// <summary>The ticks of the date and time, to the microsecond, if the text is one.</summary>
    public static bool TryParse(string text, out long ticks)
    {
        var isLocal = DateTime.TryParseExact(
            text,
            Formats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var value
        );

        ticks = value.Ticks - (value.Ticks % 10);

        return isLocal;
    }

    /// <summary>The literal in a constraint. It is standard SQL, which PostgreSQL reads as written; the SQLite renderers drop the type.</summary>
    public static string Sql(long ticks) =>
        "TIMESTAMP '"
        + new DateTime(ticks).ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture)
        + "'";
}
