using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing.Migrations;

/// <summary>Where a <c>sql</c> block ends and what is wrong with it.</summary>
/// <param name="CloseBrace">
/// The index of the <c>}</c>. <see langword="null"/> when a reading never ends; when two readings end at different places
/// and both end, the later one, after which the file is read on.
/// </param>
/// <param name="Problem">What <c>ORM238</c> says, or <see langword="null"/>.</param>
/// <param name="StatementCount">How many statements the body holds.</param>
/// <param name="ProblemStart">The index where what is wrong starts.</param>
internal sealed record SqlBlockEnd(
    int? CloseBrace,
    string? Problem,
    int StatementCount,
    int ProblemStart = 0
);

/// <summary>
/// Finds the <c>}</c> that closes a <c>sql</c> block: the braces are counted outside of what the database reads as one
/// piece. A block for both databases is read by the rules of each, and they have to agree. It reads each character once
/// for each database.
/// </summary>
internal static class SqlBlockScanner
{
    public static SqlBlockEnd FindEnd(string text, int openBrace, SqlDialects dialects)
    {
        if (dialects == SqlDialects.PostgreSql || dialects == SqlDialects.Sqlite)
        {
            return new SqlReading(text, openBrace, dialects).Read();
        }

        var postgres = new SqlReading(text, openBrace, SqlDialects.PostgreSql).Read();
        var sqlite = new SqlReading(text, openBrace, SqlDialects.Sqlite).Read();

        if (postgres.CloseBrace != sqlite.CloseBrace)
        {
            // Read on after the later end, so that nothing is read twice for each block that follows.
            var latest =
                postgres.CloseBrace is { } first && sqlite.CloseBrace is { } second
                    ? System.Math.Max(first, second)
                    : (int?)null;

            return new SqlBlockEnd(
                latest,
                "postgres and sqlite read this block to different ends. Write sql(postgres) and sql(sqlite).",
                System.Math.Max(postgres.StatementCount, sqlite.StatementCount),
                openBrace
            );
        }

        return Both(postgres, sqlite) with
        {
            StatementCount = System.Math.Max(postgres.StatementCount, sqlite.StatementCount),
        };
    }

    /// <summary>
    /// The statements of a body, each as written and without its <c>;</c>, as one database reads them: what a driver
    /// that sends one statement at a time is given. A comment goes with the statement that follows it.
    /// </summary>
    /// <exception cref="System.ArgumentException">
    /// The body cannot stand between braces, as one that no file holds.
    /// </exception>
    public static IReadOnlyList<string> Statements(string body, SqlDialects dialect)
    {
        // The new line ends a '--' comment that the body may end in, which would otherwise hide the '}'.
        var block = "{" + body + "\n}";
        var reading = new SqlReading(block, openBrace: 0, dialect);
        var end = reading.Read();

        if (end.Problem is not null || end.CloseBrace != block.Length - 1)
        {
            throw new System.ArgumentException(
                end.Problem ?? "The 'sql' body closes a brace that it did not open.",
                nameof(body)
            );
        }

        var statements = new List<string>();
        var start = 1;

        foreach (var semicolon in reading.StatementEnds)
        {
            statements.Add(block.Substring(start, semicolon - start).Trim());
            start = semicolon + 1;
        }

        // The last one may lack its ';'.
        if (statements.Count < end.StatementCount)
        {
            statements.Add(block.Substring(start, block.Length - 1 - start).Trim());
        }

        return statements;
    }

    /// <summary>
    /// Whether a statement of PostgreSQL asks who sends it for a value, with a <c>$1</c> that is not in a text, a
    /// comment, a routine or a <c>PREPARE</c>.
    /// </summary>
    public static bool RefersToACallerParameter(string statement)
    {
        var reading = new SqlReading("{" + statement + "\n}", openBrace: 0, SqlDialects.PostgreSql);

        reading.Read();

        return reading.RefersToACallerParameter;
    }

    // What one database alone finds wrong is told as its own: the other reads something else there.
    private static SqlBlockEnd Both(SqlBlockEnd postgres, SqlBlockEnd sqlite) =>
        (postgres.Problem, sqlite.Problem) switch
        {
            (null, { } problem) => sqlite with { Problem = OnlyIn("sqlite", problem) },
            ({ } problem, null) => postgres with { Problem = OnlyIn("postgres", problem) },
            _ => postgres,
        };

    private static string OnlyIn(string dialect, string problem) =>
        $"as {dialect} reads this block, {problem} Write sql(postgres) and sql(sqlite).";
}
