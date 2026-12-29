using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A <c>DateTime</c> written in GoodbQL: ISO 8601 text that says its offset, taken as an instant.</summary>
internal static class InstantLiteral
{
    private static readonly Regex Shape = new(
        @"^\d{4}-\d\d-\d\d[T ]\d\d:\d\d(:\d\d(\.\d{1,7})?)?(Z|[+-]\d\d:\d\d)$",
        RegexOptions.CultureInvariant
    );

    /// <summary>The UTC ticks of the instant, to the microsecond, if the text is one.</summary>
    public static bool TryParse(string text, out long utcTicks)
    {
        var isInstant = DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var value
        );

        utcTicks = value.UtcTicks - (value.UtcTicks % 10);

        return isInstant
            && Shape.IsMatch(text)
            && !LiteralHour.IsTwentyFour(text, "yyyy-MM-ddT".Length);
    }

    /// <summary>The literal in a constraint. It is standard SQL, which PostgreSQL reads as written; the SQLite renderers drop the type and the offset.</summary>
    public static string Sql(long utcTicks)
    {
        var text = StoredMoment.Text(utcTicks);
        var isInfinite = text is StoredMoment.Infinity or StoredMoment.NegativeInfinity;
        var offset = isInfinite ? string.Empty : "+00";

        return $"TIMESTAMP WITH TIME ZONE '{text}{offset}'";
    }
}
