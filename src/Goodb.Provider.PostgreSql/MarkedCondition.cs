using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// A condition that stands in front of statements in their batch: one that does not hold fails a cast, and the server
/// runs nothing that comes after it. What the cast fails on is a marker, which says which condition it was and never what
/// it compared.
/// </summary>
internal static class MarkedCondition
{
    private const string InvalidText = "22P02";

    /// <summary>The expression, which is true or fails.</summary>
    /// <param name="condition">The condition, in SQL. What is not known does not hold.</param>
    /// <param name="marker">A text of Goodb, with no quote in it.</param>
    // The text is joined when the statement runs: a constant would fail as the statement is planned.
    public static string Of(string condition, string marker) =>
        $"CASE WHEN {condition} THEN true ELSE CAST(pg_catalog.concat('{marker}') AS boolean) END";

    /// <summary>Whether a failure is that of a condition whose marker is, or begins with, a text.</summary>
    public static bool IsFailureOf(PostgresException failure, string marker) =>
        failure.SqlState == InvalidText
        && failure.MessageText.Contains(marker, StringComparison.Ordinal);
}
