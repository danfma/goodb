using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A provider under test, set up from one authored source (FR-007): PostgreSQL runs against a database
/// of its own (<see cref="PostgresDatabase"/>); SQLite runs against a fresh shared in-memory store (no Docker). Either way the
/// schema is applied and an <see cref="ISessionFactory"/> with the generated units is returned. Each
/// instance is an isolated store; dispose tears it down.
/// </summary>
internal sealed class ProviderHarness : IAsyncDisposable
{
    private readonly PostgresDatabase? _database;

    private ProviderHarness(
        ISessionFactory factory,
        string connectionString,
        PostgresDatabase? database
    )
    {
        Factory = factory;
        ConnectionString = connectionString;
        _database = database;
    }

    public ISessionFactory Factory { get; }

    /// <summary>For what another tool would do with the same database.</summary>
    public string ConnectionString { get; }

    public static async Task<ProviderHarness> CreateAsync(string provider)
    {
        var harness = await CreateEmptyAsync(provider);

        try
        {
            if (provider == "postgres")
            {
                await GoodbPostgres.EnsureCreatedAsync(harness.ConnectionString);
            }
            else
            {
                await GoodbSqlite.EnsureCreatedAsync(harness.ConnectionString);
            }

            return harness;
        }
        catch
        {
            await harness.DisposeAsync();
            throw;
        }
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
                    database: null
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
    internal static async Task<ProviderHarness> CreatePostgresAsync(Func<string, Task> createSchema)
    {
        var database = await PostgresDatabase.CreateAsync();

        try
        {
            await createSchema(database.ConnectionString);

            return new ProviderHarness(
                GoodbPostgres.CreateSessionFactory(database.ConnectionString),
                database.ConnectionString,
                database
            );
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs plain SQL, as another tool would.</summary>
    public async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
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
        _database is null
            ? new SqliteConnection(ConnectionString)
            : new NpgsqlConnection(ConnectionString);

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();

        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }
}
