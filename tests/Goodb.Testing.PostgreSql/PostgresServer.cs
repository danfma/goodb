using Testcontainers.PostgreSql;

namespace Goodb.Testing.PostgreSql;

/// <summary>
/// The PostgreSQL container that the tests of an assembly share, which starts when first asked for: a container for each test
/// left the machine without memory, and some did not answer in time. What belongs to the whole server, such as a
/// role, is shared by the tests: give it a name that no other test uses.
/// </summary>
/// <remarks>
/// The assembly has to call <see cref="StopAsync"/> once its tests have run, so that no container is left where the
/// Testcontainers resource reaper does not run.
/// </remarks>
public static class PostgresServer
{
    private static readonly Lazy<Task<PostgreSqlContainer>> Container = new(StartAsync);

    /// <summary>The connection string of the default database of the server.</summary>
    internal static async Task<string> ConnectionStringAsync()
    {
        var server = await Container.Value;

        return server.GetConnectionString();
    }

    /// <summary>The container, which holds the tools of PostgreSQL, such as <c>psql</c>.</summary>
    internal static Task<PostgreSqlContainer> ContainerAsync() => Container.Value;

    /// <summary>Disposes the container, if one started.</summary>
    public static async Task StopAsync()
    {
        if (Container is { IsValueCreated: true, Value.IsCompletedSuccessfully: true })
        {
            var server = await Container.Value;
            await server.DisposeAsync();
        }
    }

    // Every test has pools of its own, and they add up to more than the 100 connections of the default. Each creates the
    // tables of a whole project in one transaction, which locks every one of them and its indexes, and those that run
    // together do not fit into the 64 locks for each connection of the default ("out of shared memory").
    private static async Task<PostgreSqlContainer> StartAsync()
    {
        var server = new PostgreSqlBuilder("postgres:16-alpine")
            .WithCommand("-c", "max_connections=500", "-c", "max_locks_per_transaction=256")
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
