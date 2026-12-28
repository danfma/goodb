using System.Globalization;
using Npgsql;

namespace Goodb.FunctionalTests.Infra;

/// <summary>
/// The databases of one run of the tests, in a PostgreSQL server that is used for nothing else. The schema is made once,
/// in a template, and each test takes a copy of it, which is dropped when the test ends.
/// </summary>
public sealed class TestDatabases : IAsyncDisposable
{
    /// <summary>The role that the application connects with: no superuser, no <c>BYPASSRLS</c>, owner of nothing.</summary>
    public const string ApplicationRole = "test_application";

    private const string ApplicationPassword = "test_application";

    // Of each pool, one for each connection string and data source, so that many stay under 'max_connections'.
    private const int PoolSize = 5;

    // Roles belong to the server: another run may create this one at the same moment.
    private const string CreateRole = $"""
        DO $$ BEGIN
          CREATE ROLE {ApplicationRole} LOGIN PASSWORD '{ApplicationPassword}' NOSUPERUSER NOBYPASSRLS;
        EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL;
        END $$
        """;

    // What the application may do. Grants are in the database, so each copy of the template has them.
    private const string Grant = $"""
        DO $$
        DECLARE name text;
        BEGIN
          FOR name IN SELECT nspname FROM pg_namespace
            WHERE nspname !~ '^pg_' AND nspname NOT IN ('information_schema', 'goodb')
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA %I TO {ApplicationRole}', name);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA %I TO {ApplicationRole}', name);
            EXECUTE format('GRANT USAGE ON ALL SEQUENCES IN SCHEMA %I TO {ApplicationRole}', name);
          END LOOP;
        END $$
        """;

    private readonly NpgsqlConnection _run;
    private readonly NpgsqlDataSource _server;
    private readonly string _serverConnectionString;
    private readonly long _key;
    private readonly string _prefix;
    private int _copies;

    private TestDatabases(NpgsqlConnection run, NpgsqlConnectionStringBuilder server, long key)
    {
        _run = run;
        _server = NpgsqlDataSource.Create(server.ConnectionString);
        _serverConnectionString = server.ConnectionString;
        _key = key;
        _prefix = PrefixOf(key);
    }

    private string Template => _prefix + "template";

    /// <summary>
    /// Drops what runs that were killed have left, and makes the template.
    /// </summary>
    /// <param name="serverConnectionString">A superuser of the server.</param>
    /// <param name="createSchema">Makes the tables in the database of the connection string that it is given.</param>
    public static async Task<TestDatabases> StartAsync(
        string serverConnectionString,
        Func<string, Task> createSchema
    )
    {
        var server = new NpgsqlConnectionStringBuilder(serverConnectionString)
        {
            Database = "postgres",
            MaxPoolSize = PoolSize,
            Timeout = 60,
        };

        // Not of a pool: it holds the lock of this run, which the server frees when the process dies. It is kept alive,
        // so that nothing ends it for being idle while the tests run.
        var run = new NpgsqlConnectionStringBuilder(server.ConnectionString)
        {
            Pooling = false,
            KeepAlive = 10,
        };

        var databases = new TestDatabases(
            new NpgsqlConnection(run.ConnectionString),
            server,
            Random.Shared.NextInt64()
        );

        try
        {
            await databases.HoldLockAsync();
            await databases.DropLeftBehindAsync();
            await databases.CreateTemplateAsync(createSchema);
        }
        catch
        {
            // Only the connections: the next run drops what is left, and the failure stays the one that is thrown.
            await databases.CloseAsync();
            throw;
        }

        return databases;
    }

    /// <summary>A copy of the template, for one test.</summary>
    public async Task<TestDatabase> CreateAsync()
    {
        var name =
            _prefix + Interlocked.Increment(ref _copies).ToString(CultureInfo.InvariantCulture);

        await ExecuteAsync($"CREATE DATABASE {name} TEMPLATE {Template}");

        var owner = new NpgsqlConnectionStringBuilder(_serverConnectionString) { Database = name };

        var application = new NpgsqlConnectionStringBuilder(owner.ConnectionString)
        {
            Username = ApplicationRole,
            Password = ApplicationPassword,
        };

        return new TestDatabase(this, name, application.ConnectionString, owner.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await DropAsync(_prefix);
        }
        finally
        {
            await CloseAsync();
        }
    }

    internal Task DropDatabaseAsync(string name) =>
        ExecuteAsync($"DROP DATABASE IF EXISTS {name} WITH (FORCE)");

    private async Task CloseAsync()
    {
        try
        {
            await _server.DisposeAsync();
        }
        finally
        {
            await _run.DisposeAsync();
        }
    }

    private async Task HoldLockAsync()
    {
        await _run.OpenAsync();
        await CallLockAsync("pg_advisory_lock", _key);
    }

    private async Task CreateTemplateAsync(Func<string, Task> createSchema)
    {
        await ExecuteAsync(CreateRole);
        await RequireHeldByPoliciesAsync();
        await ExecuteAsync($"CREATE DATABASE {Template}");

        var template = new NpgsqlConnectionStringBuilder(_serverConnectionString)
        {
            Database = Template,
        }.ConnectionString;

        await createSchema(template);

        await using (var grants = NpgsqlDataSource.Create(template))
        {
            await using var grant = grants.CreateCommand(Grant);
            await grant.ExecuteNonQueryAsync();
        }

        // PostgreSQL copies no database that somebody is connected to, and a pool keeps connections.
        await ExecuteAsync($"ALTER DATABASE {Template} WITH ALLOW_CONNECTIONS false");

        await ExecuteAsync(
            $"SELECT pg_terminate_backend(pid, 5000) FROM pg_stat_activity WHERE datname = '{Template}'"
        );
    }

    // A role of this name may have been there before, made by somebody else.
    private async Task RequireHeldByPoliciesAsync()
    {
        await using var command = _server.CreateCommand(
            $"SELECT rolsuper OR rolbypassrls FROM pg_roles WHERE rolname = '{ApplicationRole}'"
        );

        if (await command.ExecuteScalarAsync() is true)
        {
            throw new InvalidOperationException(
                $"The role {ApplicationRole} is a superuser or has BYPASSRLS: no policy would hold it."
            );
        }
    }

    // A run holds the lock of its number while it lives: a lock that can be taken is that of a run that died.
    private async Task DropLeftBehindAsync()
    {
        var keys = new List<long>();

        await using (
            var command = _server.CreateCommand(
                "SELECT DISTINCT substr(datname, 8, 16) FROM pg_database WHERE datname ~ '^testdb_[0-9a-f]{16}_'"
            )
        )
        {
            await using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                var key = long.Parse(
                    reader.GetString(0),
                    NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture
                );

                keys.Add(key);
            }
        }

        foreach (var key in keys)
        {
            // A lock is taken again by the connection that holds it, so this run is left out.
            if (key != _key && await CallLockAsync("pg_try_advisory_lock", key) is true)
            {
                await DropAsync(PrefixOf(key));
                await CallLockAsync("pg_advisory_unlock", key);
            }
        }
    }

    private async Task DropAsync(string prefix)
    {
        var names = new List<string>();

        await using (
            var command = _server.CreateCommand(
                $"SELECT datname FROM pg_database WHERE starts_with(datname, '{prefix}')"
            )
        )
        {
            await using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                names.Add(reader.GetString(0));
            }
        }

        foreach (var name in names)
        {
            await DropDatabaseAsync(name);
        }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var command = _server.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<object?> CallLockAsync(string function, long key)
    {
        await using var command = new NpgsqlCommand($"SELECT {function}($1)", _run);
        command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = key });

        return await command.ExecuteScalarAsync();
    }

    private static string PrefixOf(long key) =>
        string.Create(CultureInfo.InvariantCulture, $"testdb_{key:x16}_");
}

/// <summary>The database of one test.</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private readonly TestDatabases _databases;
    private readonly string _name;

    internal TestDatabase(
        TestDatabases databases,
        string name,
        string connectionString,
        string ownerConnectionString
    )
    {
        _databases = databases;
        _name = name;
        ConnectionString = connectionString;
        OwnerConnectionString = ownerConnectionString;
    }

    /// <summary>For the application under test: the policies of the schema hold it.</summary>
    public string ConnectionString { get; }

    /// <summary>A superuser, to arrange and to look at what the policies would hide.</summary>
    public string OwnerConnectionString { get; }

    public async ValueTask DisposeAsync()
    {
        // What the pools hold of a database that is gone stays open on this side, and adds up over many tests.
        foreach (var connectionString in new[] { ConnectionString, OwnerConnectionString })
        {
            await using var connection = new NpgsqlConnection(connectionString);
            NpgsqlConnection.ClearPool(connection);
        }

        await _databases.DropDatabaseAsync(_name);
    }
}
