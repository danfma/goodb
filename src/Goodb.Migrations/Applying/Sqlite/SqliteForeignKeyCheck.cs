using System.Data.Common;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>A foreign key that rows do not satisfy, or that a table has to one which is not there.</summary>
internal sealed record SqliteOrphans(string Table, string Parent, long Count);

/// <summary>
/// The check of the foreign keys before a migration commits, which SQLite does not make of itself: they are off while a
/// migration runs, and its own check only returns rows.
/// </summary>
internal static class SqliteForeignKeyCheck
{
    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    /// <summary>How many rows have no parent, by table and parent.</summary>
    public const string Orphans =
        "SELECT \"table\", parent, count(*) AS n FROM pragma_foreign_key_check GROUP BY 1, 2";

    /// <summary>Each foreign key to a table that is not there, as a person reads it.</summary>
    public const string MissingTables =
        "SELECT 'the table \"' || s.name || '\" has a foreign key to \"' || f.\"table\" || '\", which is not there' "
        + "FROM main.sqlite_schema s, pragma_foreign_key_list(s.name, 'main') f WHERE s.type = 'table' "
        + "AND NOT EXISTS (SELECT 1 FROM main.sqlite_schema t WHERE t.type = 'table' "
        + "AND t.name = f.\"table\" COLLATE NOCASE) ORDER BY 1";

    /// <summary>The rows that have no parent, by table and parent.</summary>
    public static ValueTask<List<SqliteOrphans>> OrphansAsync(
        SqliteCatalog catalog,
        CancellationToken cancellationToken
    ) =>
        catalog.RowsAsync(
            Orphans + " ORDER BY 1, 2",
            static x => new SqliteOrphans(
                x.GetValue<string>(0),
                x.GetValue<string>(1),
                x.GetValue<long>(2)
            ),
            cancellationToken
        );

    /// <param name="catalog">The database, in the transaction of the migration.</param>
    /// <param name="before">The rows without a parent when it began.</param>
    /// <param name="rebuilt">The tables that were rebuilt, which may have none, nor may those that refer to them.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async ValueTask RefuseAsync(
        SqliteCatalog catalog,
        IReadOnlyList<SqliteOrphans> before,
        IReadOnlySet<string> rebuilt,
        CancellationToken cancellationToken
    )
    {
        await RefuseMissingTablesAsync(catalog, cancellationToken).ConfigureAwait(false);

        var after = await OrphansAfterAsync(catalog, cancellationToken).ConfigureAwait(false);

        var refused = after.FirstOrDefault(x =>
            rebuilt.Contains(x.Table)
            || rebuilt.Contains(x.Parent)
            || x.Count
                > before.Where(y => y.Table == x.Table && y.Parent == x.Parent).Sum(y => y.Count)
        );

        if (refused is null)
        {
            return;
        }

        var keys = await catalog
            .RowsAsync(
                "SELECT \"from\", coalesce(\"to\", 'rowid') FROM pragma_foreign_key_list(@p1) WHERE \"table\" = @p2 ORDER BY id",
                static x => (From: x.GetValue<string>(0), To: x.GetValue<string>(1)),
                cancellationToken,
                refused.Table,
                refused.Parent
            )
            .ConfigureAwait(false);

        var queries = keys.Select(x => Query(refused, x.From, x.To));
        var child = Renderer.Quote(refused.Table);
        var columns = string.Join(", ", keys.Select(x => Renderer.Quote(x.From)));

        throw new StatementRefusedException(
            DiagnosticDescriptors.ExistingRowsRefuse,
            $"{child} has rows whose {columns} matches no row of {Renderer.Quote(refused.Parent)}. "
                + string.Join(" ", queries)
        );
    }

    private static async ValueTask<List<SqliteOrphans>> OrphansAfterAsync(
        SqliteCatalog catalog,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await OrphansAsync(catalog, cancellationToken).ConfigureAwait(false);
        }
        catch (DbException failure)
        {
            throw new StatementRefusedException(
                DiagnosticDescriptors.FailedMigrationStatement,
                $"A foreign key refers to columns that are no longer unique: {failure.Message}"
            );
        }
    }

    private static string Query(SqliteOrphans orphans, string from, string to)
    {
        var (column, key) = ($"child.{Renderer.Quote(from)}", $"parent.{Renderer.Quote(to)}");

        return $"SELECT child.* FROM {Renderer.Quote(orphans.Table)} AS child LEFT JOIN "
            + $"{Renderer.Quote(orphans.Parent)} AS parent ON {key} = {column} "
            + $"WHERE {column} IS NOT NULL AND {key} IS NULL;";
    }

    // A key to a table that is not there is found by no row, and makes every write to its table fail.
    private static async ValueTask RefuseMissingTablesAsync(
        SqliteCatalog catalog,
        CancellationToken cancellationToken
    )
    {
        var missing = await catalog
            .TextsAsync(MissingTables, cancellationToken)
            .ConfigureAwait(false);

        if (missing.Count > 0)
        {
            throw new StatementRefusedException(
                DiagnosticDescriptors.SqliteWouldLose,
                $"{string.Join(", ", missing)}; a rebuild or a drop would lose or break it."
            );
        }
    }
}
