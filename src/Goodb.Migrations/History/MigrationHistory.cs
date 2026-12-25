using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.MigrationDdl;

namespace Goodb.Migrations.History;

/// <summary>
/// The tool-managed migration-history table in the target database (Feature 014). Helpers are
/// session-scoped so the runner can record an applied migration in the **same transaction** as that
/// migration's DDL (atomicity, FR-009). PostgreSQL-first; the table DDL renders via the runtime renderer.
/// </summary>
public static class MigrationHistory
{
    /// <summary>The history table name.</summary>
    public const string TableName = "goodb_migration_history";

    private static readonly TableSnapshot Table = new(
        Schema: null,
        Name: TableName,
        Columns: new[]
        {
            new ColumnSnapshot("id", "String", NotNull: true, PrimaryKey: true, Default: null),
            new ColumnSnapshot("name", "String", NotNull: true, PrimaryKey: false, Default: null),
            new ColumnSnapshot(
                "content_hash",
                "String",
                NotNull: true,
                PrimaryKey: false,
                Default: null
            ),
            new ColumnSnapshot(
                "applied_at",
                "DateTime",
                NotNull: true,
                PrimaryKey: false,
                Default: "now()"
            ),
        },
        Constraints: Array.Empty<ConstraintSnapshot>()
    );

    /// <summary>Creates the history table if absent (within the caller's transaction). FR-017.</summary>
    public static async ValueTask EnsureTableAsync(IDbSession db, CancellationToken ct = default)
    {
        var sql = MigrationDdlRenderers.For(db.Dialect).Render(new CreateTableOperation(Table))!;
        await db.ExecuteAsync(new PreparedStatement(sql), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the history table is where <see cref="EnsureTableAsync"/> would create it. It only reads, so it needs no
    /// lock and no transaction. Only PostgreSQL is asked: on another dialect the answer is no.
    /// </summary>
    internal static async ValueTask<bool> ExistsAsync(IDbSession db, CancellationToken ct)
    {
        if (db.Dialect != DialectId.PostgreSql)
        {
            return false;
        }

        var sql =
            $"SELECT 1 FROM pg_tables WHERE schemaname = current_schema() AND tablename = '{TableName}'";

        var rows = db.QueryAsync(
            new PreparedStatement(sql),
            static reader => reader.GetValue<int>(0),
            ct
        );

        await foreach (var _ in rows.ConfigureAwait(false))
        {
            return true;
        }

        return false;
    }

    /// <summary>Reads the applied migrations (ordered by id) within the caller's transaction.</summary>
    public static async ValueTask<IReadOnlyList<MigrationRecord>> GetAppliedAsync(
        IDbSession db,
        CancellationToken ct = default
    )
    {
        var sql =
            $"SELECT \"id\", \"name\", \"content_hash\", \"applied_at\" FROM \"{TableName}\" ORDER BY \"id\"";
        var rows = new List<MigrationRecord>();
        await foreach (
            var rec in db.QueryAsync(
                    new PreparedStatement(sql),
                    static reader => new MigrationRecord(
                        reader.GetValue<string>(0),
                        reader.GetValue<string>(1),
                        reader.GetValue<string>(2),
                        reader.GetValue<DateTime>(3)
                    ),
                    ct
                )
                .ConfigureAwait(false)
        )
        {
            rows.Add(rec);
        }

        return rows;
    }

    /// <summary>Records an applied migration within the caller's transaction (atomic with its DDL).</summary>
    public static async ValueTask RecordAsync(
        IDbSession db,
        Migration migration,
        CancellationToken ct = default
    )
    {
        var sql =
            $"INSERT INTO \"{TableName}\" (\"id\", \"name\", \"content_hash\") VALUES ($1, $2, $3)";
        await db.ExecuteAsync(
                new PreparedStatement(
                    sql,
                    writer =>
                    {
                        writer.Write(1, migration.Id);
                        writer.Write(2, migration.Name);
                        writer.Write(3, migration.ContentHash);
                    }
                ),
                ct
            )
            .ConfigureAwait(false);
    }
}
