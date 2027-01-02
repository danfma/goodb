using System.Data.Common;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Tells whether two defaults of one column give it the same value (125): by their text, and else constants and the clock by
/// the value that the column would hold. A function that may do something is never called.
/// </summary>
internal sealed class SqliteDefaultComparison(SqliteCatalog catalog)
{
    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    private static readonly HashSet<string> Clock = new(SqliteNameComparer.Instance)
    {
        "strftime",
        "datetime",
        "date",
        "time",
        "julianday",
        "unixepoch",
    };

    // The words that are a value by themselves; SQLite takes any other one for a text.
    private static readonly HashSet<string> Values = new(SqliteNameComparer.Instance)
    {
        "true",
        "false",
        "null",
        "current_timestamp",
        "current_date",
        "current_time",
    };

    /// <param name="declared">The default of the migrations.</param>
    /// <param name="actual">That of the table, as it was written.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<DefaultComparison> CompareAsync(
        ExpectedDefault declared,
        string actual,
        CancellationToken cancellationToken
    )
    {
        if (
            SqliteToken.Of(actual) is not { } ofTable
            || SqliteToken.Of(declared.Sql) is not { } ofMigrations
        )
        {
            return DefaultComparison.Of(false);
        }

        if (SqliteExpressionText.Normalize(ofTable) == SqliteExpressionText.Normalize(ofMigrations))
        {
            return DefaultComparison.Of(true);
        }

        if (declared.IsCall || !IsComputable(ofTable))
        {
            return DefaultComparison.Of(false);
        }

        var type = Renderer.ColumnTypeName(declared.Column).Split(' ')[0];

        var collation =
            declared.Column.DslType == GoodbType.Decimal
                ? " COLLATE " + SqliteRenderer.DecimalCollation
                : string.Empty;

        // The cast gives one side the affinity of the column, which SQLite gives the other as it does to a value that it
        // stores. A cast of that one too would take 'true' for 0.
        try
        {
            var same = await catalog
                .NumberAsync(
                    $"SELECT ({Value(actual, ofTable)}){collation} IS CAST({declared.Sql} AS {type})",
                    cancellationToken
                )
                .ConfigureAwait(false);

            return DefaultComparison.Of(same != 0);
        }
        catch (DbException failure)
        {
            return DefaultComparison.NotCompared(failure.Message);
        }
    }

    private static bool IsComputable(List<SqliteToken> tokens) =>
        !tokens
            .Where(
                (x, i) =>
                    x.Kind is SqliteTokenKind.Word or SqliteTokenKind.Name
                    && i + 1 < tokens.Count
                    && tokens[i + 1].Is("(")
                    && !Clock.Contains(x.Value)
            )
            .Any();

    // A word or a name alone is a text in a DEFAULT, and a column anywhere else.
    private static string Value(string sql, List<SqliteToken> tokens) =>
        tokens is [var only]
        && (
            only.Kind == SqliteTokenKind.Name
            || only.Kind == SqliteTokenKind.Word
                && !char.IsAsciiDigit(only.Value[0])
                && !Values.Contains(only.Value)
        )
            ? "'" + only.Value.Replace("'", "''", StringComparison.Ordinal) + "'"
            : sql;
}
