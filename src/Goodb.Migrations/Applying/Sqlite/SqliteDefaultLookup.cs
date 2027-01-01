using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Compares the defaults of the columns of a SQLite database with those of the migrations (125): by their text, and else
/// constants and the clock by the value that the column would hold. A function that may do something is never called.
/// </summary>
internal sealed class SqliteDefaultLookup(IDbSession session) : IDefaultLookup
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

    private readonly SqliteCatalog _catalog = new(session);

    /// <inheritdoc/>
    public async ValueTask<DefaultReview> ReviewAsync(
        IReadOnlyList<PhysicalTable> tables,
        IReadOnlySet<(string Entity, string Column)> kept,
        CancellationToken cancellationToken
    )
    {
        var differing = new List<string>();
        var warnings = new List<string>();

        foreach (var table in tables)
        {
            var expected = ExpectedDefault
                .Of([table], kept, Renderer.ColumnDefaultOf)
                .Where(x => !NumbersRows(table, x.Column))
                .ToList();

            if (expected.Count == 0)
            {
                continue;
            }

            var found = await FoundAsync(table.Table, cancellationToken).ConfigureAwait(false);

            foreach (var declared in expected)
            {
                if (!found.TryGetValue(declared.Column.Name, out var column))
                {
                    continue;
                }

                await CompareAsync(declared, column, differing, warnings, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return new DefaultReview(differing, warnings);
    }

    // The insert writes such a key itself, as SQLite never looks at its default.
    private static bool NumbersRows(PhysicalTable table, ColumnDef column)
    {
        var isTheKey =
            column.PrimaryKey
            || table.Constraints.Any(x =>
                x.Kind == ConstraintIrKind.PrimaryKey
                && x.Columns is [var only]
                && only == column.Name
            );

        return isTheKey && SqliteRenderer.NumbersRows(column.DslType.Name);
    }

    private async ValueTask CompareAsync(
        ExpectedDefault declared,
        FoundDefault found,
        List<string> differing,
        List<string> warnings,
        CancellationToken cancellationToken
    )
    {
        var table = Renderer.QualifyTable(declared.Table);
        var column = Renderer.Quote(declared.Column.Name);

        var remedy = SqliteConstraintDialect.RebuildRemedy(
            table,
            $"DEFAULT {declared.Sql} on its column {column}"
        );

        if (found.IsComputed)
        {
            differing.Add(DefaultFindings.Computed(table, column, declared.Sql));

            return;
        }

        if (found.Sql.Length == 0)
        {
            differing.Add(DefaultFindings.Missing(table, column, declared.Sql, remedy));

            return;
        }

        var comparison = await ComparisonAsync(declared, found.Sql, cancellationToken)
            .ConfigureAwait(false);

        if (comparison.Unread is { } why)
        {
            warnings.Add(DefaultFindings.NotCompared(table, column, why));
        }
        else if (!comparison.IsSame)
        {
            differing.Add(DefaultFindings.Another(table, column, found.Sql, declared.Sql, remedy));
        }
    }

    private async ValueTask<DefaultComparison> ComparisonAsync(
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

        try
        {
            var same = await _catalog
                .NumberAsync(
                    $"SELECT CAST({Value(actual, ofTable)} AS {type}){collation} IS CAST({declared.Sql} AS {type})",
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

    private async ValueTask<Dictionary<string, FoundDefault>> FoundAsync(
        TableRef table,
        CancellationToken cancellationToken
    )
    {
        // A column that is computed is a hidden one of these kinds.
        var rows = await _catalog
            .RowsAsync(
                "SELECT name, coalesce(dflt_value, ''), hidden IN (2, 3) FROM pragma_table_xinfo(@p1, 'main')",
                static x =>
                    (
                        Name: x.GetValue<string>(0),
                        Found: new FoundDefault(x.GetValue<string>(1), x.GetValue<long>(2) != 0)
                    ),
                cancellationToken,
                SqliteRenderer.TableName(table)
            )
            .ConfigureAwait(false);

        return rows.ToDictionary(x => x.Name, x => x.Found, SqliteNameComparer.Instance);
    }

    // What a column has; its text is empty for none.
    private readonly record struct FoundDefault(string Sql, bool IsComputed);
}
