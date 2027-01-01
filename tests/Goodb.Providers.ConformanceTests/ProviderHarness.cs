using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Testing.PostgreSql;
using Microsoft.Data.Sqlite;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A provider under test, set up from one authored source (FR-007): PostgreSQL runs against a database
/// of its own, a copy of one where the schema was created once (<see cref="PostgresTemplate"/>); SQLite runs
/// against a fresh shared in-memory store (no Docker), where it is created. Either way the schema is there and an <see cref="ISessionFactory"/> with the generated units is returned. Each
/// instance is an isolated store; dispose tears it down.
/// </summary>
internal sealed class ProviderHarness : IAsyncDisposable
{
    // To fill a table may take more than the 30 seconds of the default on a server that many tests share.
    private const int PreparationTimeoutSeconds = 180;

    private static readonly PostgresTemplate Template = new(async connectionString =>
        await GoodbPostgres.EnsureCreatedAsync(connectionString)
    );

    // The database or the server this harness made for PostgreSQL; null for SQLite.
    private readonly IAsyncDisposable? _postgres;

    private ProviderHarness(
        ISessionFactory factory,
        string connectionString,
        IAsyncDisposable? postgres
    )
    {
        Factory = factory;
        ConnectionString = connectionString;
        _postgres = postgres;
    }

    public ISessionFactory Factory { get; private set; }

    /// <summary>For what another tool would do with the same database.</summary>
    public string ConnectionString { get; }

    /// <summary>A PostgreSQL store whose server logs the executed plan of every statement.</summary>
    public static Task<ProviderHarness> CreateExplainingPostgresAsync() =>
        StartContainerAsync(
            new PostgreSqlBuilder("postgres:16-alpine").WithCommand(
                "-c",
                "shared_preload_libraries=auto_explain",
                "-c",
                "auto_explain.log_min_duration=0",
                "-c",
                "auto_explain.log_analyze=on"
            ),
            async connectionString => await GoodbPostgres.EnsureCreatedAsync(connectionString)
        );

    /// <summary>What the PostgreSQL server has logged.</summary>
    public async Task<string> ServerLogAsync()
    {
        var (output, errors) = await ((PostgreSqlContainer)_postgres!).GetLogsAsync();

        return output + errors;
    }

    /// <summary>
    /// What the PostgreSQL server has logged once <paramref name="text"/> is in it, which may be a moment after the
    /// statement returns; after five seconds, what there is.
    /// </summary>
    public async Task<string> ServerLogWithAsync(string text)
    {
        var log = await ServerLogAsync();

        for (var attempt = 0; attempt < 50 && !log.Contains(text); attempt++)
        {
            await Task.Delay(100);
            log = await ServerLogAsync();
        }

        return log;
    }

    /// <summary>
    /// Has the plans of new connections use an index wherever a condition can be answered by one, however few the rows
    /// are.
    /// </summary>
    public Task PlanWithIndexesAsync()
    {
        var database = new NpgsqlConnectionStringBuilder(ConnectionString).Database;

        return ExecuteAsync($"ALTER DATABASE \"{database}\" SET enable_seqscan = off");
    }

    /// <summary>
    /// A store with the schema of this project. On PostgreSQL it is a copy: a test of the creation itself starts from
    /// <see cref="CreateEmptyAsync"/> and creates it.
    /// </summary>
    public static async Task<ProviderHarness> CreateAsync(string provider)
    {
        if (provider == "postgres")
        {
            return await SetUpPostgresAsync(await Template.CopyAsync(), _ => Task.CompletedTask);
        }

        var harness = await CreateEmptyAsync(provider);

        try
        {
            await GoodbSqlite.EnsureCreatedAsync(harness.ConnectionString);

            return harness;
        }
        catch
        {
            await harness.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// The same store behind a factory that logs every statement when <paramref name="logged"/> says so.
    /// </summary>
    public static async Task<ProviderHarness> CreateAsync(string provider, bool logged)
    {
        var harness = await CreateAsync(provider);

        ISessionFactory factory =
            provider == "postgres"
                ? GoodbPostgres.CreateSessionFactory(
                    harness.ConnectionString,
                    RecordedLog.PostgreSqlWhen(logged)
                )
                : GoodbSqlite.CreateSessionFactory(
                    harness.ConnectionString,
                    RecordedLog.SqliteWhen(logged)
                );

        // A database in memory goes with its last connection, so the first factory is disposed after the new one is there.
        await harness.Factory.DisposeAsync();

        harness.Factory = factory;

        return harness;
    }

    /// <summary>A database with no table, for what someone else created by hand.</summary>
    public static async Task<ProviderHarness> CreateEmptyAsync(string provider)
    {
        switch (provider)
        {
            case "postgres":
                return await CreatePostgresAsync(_ => Task.CompletedTask);

            case "sqlite":
            {
                // A unique shared in-memory database; the factory's data source keeps it alive while the
                // schema is applied (via a sibling connection on the shared cache) and the sessions run.
                var connectionString =
                    $"Data Source=conf_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
                return new ProviderHarness(
                    GoodbSqlite.CreateSessionFactory(connectionString),
                    connectionString,
                    postgres: null
                );
            }

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(provider),
                    provider,
                    "Unknown provider."
                );
        }
    }

    /// <summary>A PostgreSQL store whose schema <paramref name="createSchema"/> creates.</summary>
    internal static async Task<ProviderHarness> CreatePostgresAsync(
        Func<string, Task> createSchema
    ) => await SetUpPostgresAsync(await PostgresDatabase.CreateAsync(), createSchema);

    /// <summary>A PostgreSQL store on a server of its own image, for what the shared one cannot show.</summary>
    internal static Task<ProviderHarness> StartPostgresAsync(
        string image,
        Func<string, Task> createSchema
    ) => StartContainerAsync(new PostgreSqlBuilder(image), createSchema);

    private static async Task<ProviderHarness> StartContainerAsync(
        PostgreSqlBuilder builder,
        Func<string, Task> createSchema
    )
    {
        var container = builder.Build();

        try
        {
            await container.StartAsync();
            await PrepareAsync(container.GetConnectionString());
        }
        catch
        {
            await container.DisposeAsync();
            throw;
        }

        return await SetUpPostgresAsync(container, container.GetConnectionString(), createSchema);
    }

    // A server of its own has no template that was prepared.
    private static async Task PrepareAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString
        );

        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(
            ColumnTypesSetup.Sql + RolePolicyRoles.Sql,
            connection
        );

        await command.ExecuteNonQueryAsync();
    }

    private static Task<ProviderHarness> SetUpPostgresAsync(
        PostgresDatabase database,
        Func<string, Task> createSchema
    ) => SetUpPostgresAsync(database, database.ConnectionString, createSchema);

    // Owns the server or the database from here on.
    private static async Task<ProviderHarness> SetUpPostgresAsync(
        IAsyncDisposable postgres,
        string connectionString,
        Func<string, Task> createSchema
    )
    {
        try
        {
            await createSchema(connectionString);

            return new ProviderHarness(
                GoodbPostgres.CreateSessionFactory(connectionString),
                connectionString,
                postgres
            );
        }
        catch
        {
            await postgres.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs plain SQL, as another tool would.</summary>
    public async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = PreparationTimeoutSeconds;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The rows of a plain SQL query, the values of each joined by a space.</summary>
    public async Task<IReadOnlyList<string>> RowsAsync(string sql)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            var values = Enumerable.Range(0, reader.FieldCount).Select(reader.GetValue);

            rows.Add(string.Join(' ', values));
        }

        return rows;
    }

    private async Task<DbConnection> OpenConnectionAsync()
    {
        var connection = NewConnection();
        await connection.OpenAsync();

        return connection;
    }

    private DbConnection NewConnection() =>
        _postgres is null
            ? new SqliteConnection(ConnectionString)
            : new NpgsqlConnection(ConnectionString);

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();

        if (_postgres is not null)
        {
            await _postgres.DisposeAsync();
        }
    }
}
