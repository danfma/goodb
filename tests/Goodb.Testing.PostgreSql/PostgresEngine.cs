using Npgsql;
using Testcontainers.PostgreSql;

namespace Goodb.Testing.PostgreSql;

/// <summary>
/// What answers the tests as PostgreSQL. The variable <c>GOODB_TEST_POSTGRES</c> chooses it: without it, a container of
/// PostgreSQL; <c>memory</c>, the same container with its data in memory; or the connection string of a server that
/// somebody else started, and stops. That server has to be a new one for each run of an assembly: what the assembly
/// prepares for its databases has roles, which belong to the whole server.
/// </summary>
internal sealed class PostgresEngine : IAsyncDisposable
{
    private const string Variable = "GOODB_TEST_POSTGRES";

    private const string InMemory = "memory";

    private const string DataFolder = "/var/lib/postgresql/data";

    private const string TemplateOfEveryDatabase = "template1";

    private readonly PostgreSqlContainer? _container;

    private PostgresEngine(
        string connectionString,
        PostgreSqlContainer? container,
        string template = TemplateOfEveryDatabase
    )
    {
        ConnectionString = connectionString;
        _container = container;
        Template = template;
    }

    public string ConnectionString { get; }

    /// <summary>The database that those of the tests are copied from, and that is prepared for them.</summary>
    public string Template { get; }

    /// <summary>The container, which holds the tools of PostgreSQL, such as <c>psql</c>.</summary>
    /// <exception cref="NotSupportedException">Somebody else started the server.</exception>
    public PostgreSqlContainer Container =>
        _container
        ?? throw new NotSupportedException(
            $"Needs the container of PostgreSQL: this cannot run on the outside server of {Variable}."
        );

    public static Task<PostgresEngine> StartAsync() =>
        Environment.GetEnvironmentVariable(Variable) switch
        {
            null or "" => StartContainerAsync(NewContainer()),
            InMemory => StartContainerAsync(NewContainerInMemory()),
            var outside => UseOutsideAsync(outside),
        };

    /// <summary>The statement that makes an empty database of the tests.</summary>
    public string CreateDatabase(string name) =>
        Template == TemplateOfEveryDatabase
            ? $"CREATE DATABASE {name}"
            : $"CREATE DATABASE {name} TEMPLATE {Template}";

    /// <summary>Stops the container, or takes the template of the tests out of the server of somebody else.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();

            return;
        }

        await RunAsync(ConnectionString, $"DROP DATABASE IF EXISTS {Template} WITH (FORCE)");
    }

    // A server that somebody else started keeps its own template1 as it was: the tests get a template of theirs.
    private static async Task<PostgresEngine> UseOutsideAsync(string connectionString)
    {
        var template = $"template_{Guid.NewGuid():N}";
        await RunAsync(connectionString, $"CREATE DATABASE {template}");

        return new PostgresEngine(connectionString, container: null, template);
    }

    private static async Task RunAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    // Every test has pools of its own, and they add up to more than the 100 connections of the default. A test that
    // creates the schema, and a template, creates the tables of a whole project in one transaction, which locks every one
    // of them and its indexes, and those that run together do not fit into the 64 locks for each connection of the
    // default ("out of shared memory").
    private static PostgreSqlBuilder NewContainer() =>
        new PostgreSqlBuilder("postgres:16-alpine").WithCommand(
            "-c",
            "max_connections=500",
            "-c",
            "max_locks_per_transaction=256"
        );

    // Testcontainers gives the three settings to every container already. They are said here so that this engine is what
    // its name says whatever Testcontainers does.
    private static PostgreSqlBuilder NewContainerInMemory() =>
        NewContainer()
            .WithTmpfsMount(DataFolder)
            .WithCommand(
                "-c",
                "fsync=off",
                "-c",
                "synchronous_commit=off",
                "-c",
                "full_page_writes=off"
            );

    private static async Task<PostgresEngine> StartContainerAsync(PostgreSqlBuilder builder)
    {
        var container = builder.Build();

        try
        {
            await container.StartAsync();

            return new PostgresEngine(container.GetConnectionString(), container);
        }
        catch
        {
            await container.DisposeAsync();
            throw;
        }
    }
}
