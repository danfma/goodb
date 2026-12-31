using Npgsql;
using Testcontainers.PostgreSql;

namespace Goodb.Testing.PostgreSql;

/// <summary>
/// The PostgreSQL server that the tests of an assembly share, which starts when first asked for: a container for each test
/// left the machine without memory, and some did not answer in time. What belongs to the whole server, such as a
/// role, is shared by the tests: give it a name that no other test uses.
/// </summary>
/// <remarks>
/// The assembly has to call <see cref="StopAsync"/> once its tests have run, so that no container is left where the
/// Testcontainers resource reaper does not run.
/// </remarks>
public static class PostgresServer
{
    private static readonly List<string> Preparations = [];

    private static readonly Lazy<Task<PostgresEngine>> Engine = new(StartAsync);

    /// <summary>
    /// SQL that every database of the server starts with, such as the types that the schemas of an assembly name. It is
    /// run in the template that databases are copied from, so it has to be given before the server starts.
    /// </summary>
    public static void PrepareDatabasesWith(string sql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);

        if (Engine.IsValueCreated)
        {
            throw new InvalidOperationException("The server has started already.");
        }

        Preparations.Add(sql);
    }

    /// <summary>The connection string of the default database of the server.</summary>
    public static async Task<string> ConnectionStringAsync()
    {
        var engine = await Engine.Value;

        return engine.ConnectionString;
    }

    /// <summary>Makes an empty database that has what every database of the server starts with.</summary>
    internal static async Task CreateEmptyDatabaseAsync(string name)
    {
        var engine = await Engine.Value;

        await RunAsync(engine.CreateDatabase(name));
    }

    /// <summary>Runs a statement in the default database of the server.</summary>
    internal static async Task RunAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(await ConnectionStringAsync());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The container, which holds the tools of PostgreSQL, such as <c>psql</c>.</summary>
    /// <exception cref="NotSupportedException">The tests run on a server that somebody else started.</exception>
    internal static async Task<PostgreSqlContainer> ContainerAsync()
    {
        var engine = await Engine.Value;

        return engine.Container;
    }

    /// <summary>Disposes the container, if one started. A server that somebody else started goes on.</summary>
    public static async Task StopAsync()
    {
        if (Engine is { IsValueCreated: true, Value.IsCompletedSuccessfully: true })
        {
            var engine = await Engine.Value;
            await engine.DisposeAsync();
        }
    }

    private static async Task<PostgresEngine> StartAsync()
    {
        var engine = await PostgresEngine.StartAsync();

        try
        {
            await PrepareTemplateAsync(engine);

            return engine;
        }
        catch
        {
            await engine.DisposeAsync();
            throw;
        }
    }

    private static async Task PrepareTemplateAsync(PostgresEngine engine)
    {
        var template = new NpgsqlConnectionStringBuilder(engine.ConnectionString)
        {
            Database = engine.Template,
            // A connection left to the template would refuse the databases that are copied from it.
            Pooling = false,
        }.ConnectionString;

        foreach (var sql in Preparations)
        {
            await using var connection = new NpgsqlConnection(template);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
