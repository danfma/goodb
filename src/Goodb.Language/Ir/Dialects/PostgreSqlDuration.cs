using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// An instant with a duration on PostgreSQL (126), for a query and for a definition, so that an index and its query have one
/// text.
/// </summary>
internal static class PostgreSqlDuration
{
    /// <remarks>
    /// The <c>+</c> of a <c>timestamptz</c> is STABLE there, as an interval may have days, and no index takes it. The clock
    /// of UTC gives the same instant, and is IMMUTABLE.
    /// </remarks>
    public static string Moved(
        ArithmeticExpr arithmetic,
        DurationUnit unit,
        string instant,
        string count
    )
    {
        var moved =
            $" {ArithmeticTranslator.Symbol(arithmetic.Operator)} make_interval({NameOf(unit)} => {count})";

        return arithmetic.IsHeldBySchema && arithmetic.Type == GoodbType.DateTime
            ? $"((({instant}) AT TIME ZONE 'UTC'{moved}) AT TIME ZONE 'UTC')"
            : instant + moved;
    }

    private static string NameOf(DurationUnit unit) =>
        unit switch
        {
            DurationUnit.Second => "secs",
            DurationUnit.Minute => "mins",
            _ => "hours",
        };
}
