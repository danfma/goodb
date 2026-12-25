using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Provider.PostgreSql;
using Testcontainers.PostgreSql;

namespace Goodb.Migrations.FunctionalTests.Infra;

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

    /// <summary>Disposes the container, once every test has run.</summary>
    [After(Assembly)]
    public static async Task StopAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    public static async Task<IDataSource> OpenDataSourceAsync()
    {
        var cs = await ConnectionStringAsync();
        return GoodbPostgres.CreateDataSource(cs);
    }

    public static async Task<string> ConnectionStringAsync()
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
                // Kept before it starts, so that one that fails to is disposed too.
                _container = new PostgreSqlBuilder("postgres:16-alpine").Build();
                await _container.StartAsync();
                _connectionString = _container.GetConnectionString();
            }
        }
        finally
        {
            Gate.Release();
        }

        return _connectionString;
    }

    /// <summary>Creates a database in the shared container.</summary>
    public static async Task CreateDatabaseAsync(string name)
    {
        await ConnectionStringAsync();
        var result = await _container!.ExecScriptAsync($"CREATE DATABASE {name};");

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(result.Stderr);
        }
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
                $"DROP TABLE IF EXISTS \"{Goodb.Migrations.History.MigrationHistory.TableName}\""
            )
        );
        await db.CommitAsync();
    }

    /// <summary>A throwaway migrations directory unique to a test.</summary>
    public static string NewMigrationsDir() =>
        Path.Combine(Path.GetTempPath(), "goodb_fmig_" + Guid.NewGuid().ToString("N"));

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

    /// <summary>Books and authors; linked, books have a foreign key and authors a name.</summary>
    public static SchemaSnapshot Library(string schema, bool linked)
    {
        var id = new ColumnSnapshot("id", "Int", true, true, null);
        var name = new ColumnSnapshot("name", "String", false, false, null);
        var authorId = new ColumnSnapshot("author_id", "Int", true, false, null);

        return Snap(
            schema,
            new TableSnapshot(schema, "author", linked ? [id, name] : [id], []),
            new TableSnapshot(
                schema,
                "book",
                [id, authorId],
                linked ? [ForeignKey("book_author_id_fkey", "author_id", schema, "author")] : []
            )
        );
    }

    /// <summary>The library after books stopped naming an author.</summary>
    public static SchemaSnapshot Unrelated(string schema)
    {
        var id = new ColumnSnapshot("id", "Int", true, true, null);
        var name = new ColumnSnapshot("name", "String", false, false, null);

        return Snap(
            schema,
            new TableSnapshot(schema, "author", [id, name], []),
            new TableSnapshot(schema, "book", [id], [])
        );
    }

    /// <summary>Two tables that refer to each other.</summary>
    public static SchemaSnapshot Teams(string schema)
    {
        var id = new ColumnSnapshot("id", "Int", true, true, null);

        return Snap(
            schema,
            new TableSnapshot(
                schema,
                "player",
                [id, new ColumnSnapshot("team_id", "Int", true, false, null)],
                [ForeignKey("player_team_id_fkey", "team_id", schema, "team")]
            ),
            new TableSnapshot(
                schema,
                "team",
                [id, new ColumnSnapshot("captain_id", "Int", false, false, null)],
                [ForeignKey("team_captain_id_fkey", "captain_id", schema, "player")]
            )
        );
    }

    public static SchemaSnapshot Nothing(string schema) => Snap(schema);

    private static ConstraintSnapshot ForeignKey(
        string name,
        string column,
        string schema,
        string table
    ) =>
        new(ConstraintSnapshotKind.ForeignKey, name, [column], null)
        {
            References = new(schema, table, "id"),
        };

    private static SchemaSnapshot Snap(string schema, params TableSnapshot[] tables) =>
        new(1, new List<string> { schema }, tables);
}
