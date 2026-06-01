using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Dormant.Abstractions.Migrations;
using Dormant.Abstractions.Providers;
using Dormant.Provider.PostgreSql;
using Testcontainers.PostgreSql;

namespace Dormant.Migrations.FunctionalTests.Infra;

/// <summary>
/// One ephemeral PostgreSQL container shared across the assembly, plus DB-free snapshot fixtures and a
/// helper to materialize a migration chain on disk. Each test uses a unique migrations directory and a
/// unique module/schema name so the shared database never collides under parallel execution.
/// </summary>
public static class PostgresFixture
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly string[] NameColumns = ["name"];
    private static PostgreSqlContainer? _container;
    private static string? _connectionString;

    public static async Task<IDataSource> OpenDataSourceAsync()
    {
        var cs = await ConnectionStringAsync();
        return DormantPostgres.CreateDataSource(cs);
    }

    private static async Task<string> ConnectionStringAsync()
    {
        if (_connectionString is not null)
        {
            return _connectionString;
        }

        await Gate.WaitAsync();
        try
        {
            if (_connectionString is null)
            {
                var container = new PostgreSqlBuilder().WithImage("postgres:16-alpine").Build();
                await container.StartAsync();
                _container = container;
                _connectionString = container.GetConnectionString();
            }
        }
        finally
        {
            Gate.Release();
        }

        return _connectionString;
    }

    /// <summary>
    /// Drops the shared migration-history table so each test starts from a clean applied set. The
    /// history table is one-per-database by design; the tests share a container, so they reset it
    /// (each test still isolates its objects under a unique schema).
    /// </summary>
    public static async Task ResetHistoryAsync(IDataSource ds)
    {
        await using var db = await ds.OpenAsync();
        await db.BeginAsync();
        await db.ExecuteAsync(
            new Abstractions.Querying.PreparedStatement(
                $"DROP TABLE IF EXISTS \"{Migrations.History.MigrationHistory.TableName}\""
            )
        );
        await db.CommitAsync();
    }

    /// <summary>A throwaway migrations directory unique to a test.</summary>
    public static string NewMigrationsDir() =>
        Path.Combine(Path.GetTempPath(), "dormant_fmig_" + Guid.NewGuid().ToString("N"));

    // --- snapshot fixtures (a unique schema name per test isolates the shared DB) ---

    public static SchemaSnapshot V1(string schema) =>
        Snap(
            schema,
            new TableSnapshot(
                schema,
                "todo",
                new[]
                {
                    new ColumnSnapshot("id", "Uuid", true, true, null),
                    new ColumnSnapshot("title", "String", true, false, null),
                },
                Array.Empty<ConstraintSnapshot>()
            )
        );

    public static SchemaSnapshot V2(string schema) =>
        Snap(
            schema,
            new TableSnapshot(
                schema,
                "todo",
                new[]
                {
                    new ColumnSnapshot("id", "Uuid", true, true, null),
                    new ColumnSnapshot("title", "String", true, false, null),
                    new ColumnSnapshot("done", "Bool", true, false, null),
                },
                Array.Empty<ConstraintSnapshot>()
            ),
            new TableSnapshot(
                schema,
                "todo_list",
                new[]
                {
                    new ColumnSnapshot("id", "Uuid", true, true, null),
                    new ColumnSnapshot("name", "String", true, false, null),
                },
                new[]
                {
                    new ConstraintSnapshot(
                        ConstraintSnapshotKind.Unique,
                        "todo_list_name_key",
                        NameColumns,
                        null
                    ),
                }
            )
        );

    private static SchemaSnapshot Snap(string schema, params TableSnapshot[] tables) =>
        new(1, new List<string> { schema }, tables);
}
