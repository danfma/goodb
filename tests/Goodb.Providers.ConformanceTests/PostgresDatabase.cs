using Npgsql;
using Testcontainers.PostgreSql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// An empty PostgreSQL database of its own for one test, dropped when disposed. All of them are in one container,
/// which starts with the first: a container for each test left the machine without memory, and some did not answer
/// in time. What belongs to the whole server, such as a role, is shared: give it a name that no other test uses.
/// </summary>
internal sealed class PostgresDatabase : IAsyncDisposable
{
    private static readonly Lazy<Task<PostgreSqlContainer>> Server = new(StartServerAsync);

    private readonly string _name;

    private PostgresDatabase(string name, string connectionString)
    {
        _name = name;
        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    // FORCE ends the connections that the pools of the test still hold.
    public async ValueTask DisposeAsync() =>
        await RunOnServerAsync($"DROP DATABASE IF EXISTS {_name} WITH (FORCE)");

    public static async Task<PostgresDatabase> CreateAsync()
    {
        var name = $"conf_{Guid.NewGuid():N}";
        await RunOnServerAsync($"CREATE DATABASE {name}");
        var server = await Server.Value;

        var connectionString = new NpgsqlConnectionStringBuilder(server.GetConnectionString())
        {
            Database = name,
        }.ConnectionString;

        return new PostgresDatabase(name, connectionString);
    }

    /// <summary>Disposes the container, once every test has run.</summary>
    [After(Assembly)]
    public static async Task StopServerAsync()
    {
        if (Server is { IsValueCreated: true, Value.IsCompletedSuccessfully: true })
        {
            var server = await Server.Value;
            await server.DisposeAsync();
        }
    }

    private static async Task RunOnServerAsync(string sql)
    {
        var server = await Server.Value;
        await using var connection = new NpgsqlConnection(server.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    // Every test has pools of its own, and they add up to more than the 100 connections of the default.
    private static async Task<PostgreSqlContainer> StartServerAsync()
    {
        var server = new PostgreSqlBuilder("postgres:16-alpine")
            .WithCommand("-c", "max_connections=500")
            .Build();

        try
        {
            await server.StartAsync();

            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }
}
