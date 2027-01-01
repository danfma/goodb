using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The types that a period may be of (108), and what PostgreSQL makes of two columns of each.</summary>
internal static class PeriodTypes
{
    private const string Instant = "DateTime";
    private const string WallClock = "LocalDateTime";
    private const string Day = "Date";

    /// <summary>The types as an error lists them.</summary>
    public const string Listed = $"{Instant}, {WallClock} or {Day}";

    /// <summary>The function that makes a range of two members of the type, or null for a type that is of no period.</summary>
    public static RangeFunction? RangeOf(string dslType) =>
        dslType switch
        {
            Instant => RangeFunction.OfInstants,
            WallClock => RangeFunction.OfWallClockTimes,
            Day => RangeFunction.OfDays,
            _ => null,
        };

    /// <summary>Whether a period of the type may include its end (115): a day lasts, and a moment does not.</summary>
    public static bool MayIncludeEnd(string dslType) => dslType == Day;

    /// <summary>
    /// Whether the column of the member is that of its type: another one would be converted to the range by the time zone
    /// of the session, which no index takes.
    /// </summary>
    public static bool HasItsOwnColumn(PropertyModel member) =>
        member.ColumnType is not { } column
        || column.Name
            == member.DslType switch
            {
                Instant => "timestamptz",
                WallClock => "timestamp",
                _ => "date",
            };

    /// <summary>The period of a <c>no_overlap</c>, or null when its members are of none.</summary>
    public static PeriodDef? PeriodOf(
        IndexModel index,
        IReadOnlyList<PropertyModel> members,
        IReadOnlyDictionary<string, IReadOnlyList<string>> columns
    )
    {
        var start = members.FirstOrDefault(x => x.Name == index.Start.Name);
        var end = members.FirstOrDefault(x => x.Name == index.End.Name);

        return
            start is { StandsForReference: false }
            && end is { StandsForReference: false }
            && start.DslType == end.DslType
            && RangeOf(start.DslType) is { } range
            ? new PeriodDef(range, columns[start.Name][0], columns[end.Name][0], index.IncludesEnd)
            : null;
    }
}
