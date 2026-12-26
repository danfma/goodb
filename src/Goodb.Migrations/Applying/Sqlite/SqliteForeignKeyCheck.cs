using System.Data.Common;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>A row that has no parent by one of its columns.</summary>
/// <param name="Table">The table of the row.</param>
/// <param name="Parent">The table that it refers to.</param>
/// <param name="Column">The column that refers to it.</param>
/// <param name="Row">
/// The number of the row, or null in a table whose rows have none, where it cannot be told from another.
/// </param>
internal sealed record SqliteOrphan(string Table, string Parent, string Column, long? Row);

/// <summary>
/// The check of the foreign keys before a migration commits, which SQLite does not make of itself: they are off while a
/// migration runs, and its own check only returns rows.
/// </summary>
internal static class SqliteForeignKeyCheck
{
    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    /// <summary>
    /// The rows that have no parent, each told apart: by a count alone, a row that is mended would hide another that is
    /// orphaned.
    /// </summary>
    public const string Orphans =
        "SELECT DISTINCT c.\"table\" AS child, c.parent AS parent, coalesce(f.\"from\", '') AS via, "
        + "c.\"rowid\" AS number FROM pragma_foreign_key_check AS c "
        + "LEFT JOIN pragma_foreign_key_list(c.\"table\", 'main') AS f ON f.id = c.fkid AND f.seq = 0";

    /// <summary>Each foreign key to a table that is not there, as a person reads it.</summary>
    public const string MissingTables =
        "SELECT 'the table \"' || s.name || '\" has a foreign key to \"' || f.\"table\" || '\", which is not there' "
        + "FROM main.sqlite_schema s, pragma_foreign_key_list(s.name, 'main') f WHERE s.type = 'table' "
        + "AND NOT EXISTS (SELECT 1 FROM main.sqlite_schema t WHERE t.type = 'table' "
        + "AND t.name = f.\"table\" COLLATE NOCASE) ORDER BY 1";

    /// <summary>The rows that have no parent.</summary>
    public static ValueTask<List<SqliteOrphan>> OrphansAsync(
        SqliteCatalog catalog,
        CancellationToken cancellationToken
    ) =>
        catalog.RowsAsync(
            Orphans + " ORDER BY 1, 2, 3, 4",
            static x => new SqliteOrphan(
                x.GetValue<string>(0),
                x.GetValue<string>(1),
                x.GetValue<string>(2),
                x.IsNull(3) ? null : x.GetValue<long>(3)
            ),
            cancellationToken
        );

    /// <param name="catalog">The database, in the transaction of the migration.</param>
    /// <param name="before">The rows without a parent when it began.</param>
    /// <param name="rebuilt">The tables that were rebuilt, which may have none, nor may those that refer to them.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async ValueTask RefuseAsync(
        SqliteCatalog catalog,
        IReadOnlyList<SqliteOrphan> before,
        IReadOnlySet<string> rebuilt,
        CancellationToken cancellationToken
    )
    {
        await RefuseMissingTablesAsync(catalog, cancellationToken).ConfigureAwait(false);

        var after = await OrphansAfterAsync(catalog, cancellationToken).ConfigureAwait(false);

        var known = before.Where(x => x.Row is not null).ToHashSet();

        var refused = after.FirstOrDefault(x =>
            rebuilt.Contains(x.Table) || rebuilt.Contains(x.Parent) || !known.Contains(x)
        );

        if (refused is null)
        {
            return;
        }

        var keys = await catalog
            .RowsAsync(
                "SELECT \"from\", coalesce(\"to\", 'rowid') FROM pragma_foreign_key_list(@p1, 'main') "
                    + "WHERE \"table\" = @p2 AND \"from\" = @p3 ORDER BY id",
                static x => (From: x.GetValue<string>(0), To: x.GetValue<string>(1)),
                cancellationToken,
                refused.Table,
                refused.Parent,
                refused.Column
            )
            .ConfigureAwait(false);

        var queries = keys.Select(x => Query(refused, x.From, x.To));
        var child = Renderer.Quote(refused.Table);

        throw new StatementRefusedException(
            DiagnosticDescriptors.ExistingRowsRefuse,
            $"{child} has rows whose {Renderer.Quote(refused.Column)} matches no row of {Renderer.Quote(refused.Parent)}. "
                + string.Join(" ", queries)
        );
    }

    private static async ValueTask<List<SqliteOrphan>> OrphansAfterAsync(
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

    private static string Query(SqliteOrphan orphan, string from, string to)
    {
        var (column, key) = ($"child.{Renderer.Quote(from)}", $"parent.{Renderer.Quote(to)}");

        return $"SELECT child.* FROM {Renderer.Quote(orphan.Table)} AS child LEFT JOIN "
            + $"{Renderer.Quote(orphan.Parent)} AS parent ON {key} = {column} "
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
