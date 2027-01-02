using Goodb.Abstractions.Providers;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Reads the defaults of the columns of each table of a SQLite database, and compares them with those of the migrations (125).
/// </summary>
internal sealed class SqliteDefaultLookup(IDbSession session) : IDefaultLookup
{
    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    private readonly SqliteCatalog _catalog = new(session);

    /// <inheritdoc/>
    public async ValueTask<DefaultReview> ReviewAsync(
        IReadOnlyList<PhysicalTable> tables,
        IReadOnlySet<(string Entity, string Column)> kept,
        CancellationToken cancellationToken
    )
    {
        var findings = new DefaultFindings();
        var comparison = new SqliteDefaultComparison(_catalog);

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

                await findings
                    .AddAsync(
                        Renderer,
                        declared,
                        column,
                        (label, name) =>
                            SqliteConstraintDialect.RebuildRemedy(
                                label,
                                $"DEFAULT {declared.Sql} on its column {name}"
                            ),
                        () => comparison.CompareAsync(declared, column.Sql, cancellationToken)
                    )
                    .ConfigureAwait(false);
            }
        }

        return findings.Review;
    }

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

        return isTheKey && RowIdKey.IsNumber(column.DslType.Name);
    }
}
