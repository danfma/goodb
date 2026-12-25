using System;
using System.Globalization;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A <c>Date</c> written in GoodbQL: <c>yyyy-MM-dd</c>.</summary>
internal static class DateLiteral
{
    private const string Format = "yyyy-MM-dd";

    /// <summary>The date, if the text is one.</summary>
    public static bool TryParse(string text, out DateTime date) =>
        DateTime.TryParseExact(
            text,
            Format,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date
        );

    /// <summary>
    /// The literal in a constraint. It is standard SQL, which PostgreSQL reads as written; the SQLite renderers drop
    /// the type. The first and last dates are what the provider stores as <c>-infinity</c> and <c>infinity</c>.
    /// </summary>
    public static string Sql(DateTime date) => $"DATE '{Text(date)}'";

    private static string Text(DateTime date)
    {
        if (date == DateTime.MinValue)
        {
            return StoredMoment.NegativeInfinity;
        }

        return date == DateTime.MaxValue.Date
            ? StoredMoment.Infinity
            : date.ToString(Format, CultureInfo.InvariantCulture);
    }
}
