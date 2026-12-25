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

        var wrong = postgres.Problem is null ? sqlite : postgres;

        return wrong with
        {
            StatementCount = System.Math.Max(postgres.StatementCount, sqlite.StatementCount),
        };
    }
}
