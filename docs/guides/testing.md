# Testing Against A Real PostgreSQL

One PostgreSQL server in Docker, and a database for each test, copied from a template. The tests run in parallel, share no
rows, and run on the database of production.

- [First Of All, The Role](#first-of-all-the-role)
- [The Server](#the-server)
- [A Database For Each Test](#a-database-for-each-test)
- [The Lighter Way: A Transaction For Each Test](#the-lighter-way-a-transaction-for-each-test)
- [CI](#ci)
- [Testcontainers](#testcontainers)
- [SQLite](#sqlite)

## First Of All, The Role

**PostgreSQL lets a superuser, a role with `BYPASSRLS` and the owner of a table pass over every
[policy](multi-tenancy.md), in silence.** A test of isolation that runs as one of them sees the rows of every tenant, or
passes without proving anything. So:

- create the databases and the tables as the superuser;
- run the application, in the tests as in production, as a role that is none of the three.

What Goodb does about it:

- A migration or `EnsureCreatedAsync` writes `ENABLE ROW LEVEL SECURITY` and **not** `FORCE ROW LEVEL SECURITY`: the owner
  of a table is not held by its policy. Here the owner is the superuser that created it, and the application owns nothing.
- A session of Goodb **refuses** such a role at the first use of an entity with a policy (`InvalidOperationException`,
  "is not held by the policy"), unless `DangerouslyAllowRoleThatBypassesPolicies` is set. So do not set it in tests.
- That refusal is of Goodb's sessions only. SQL of your own, another data access library and `psql` are not asked: there
  the silence is complete.

`TestDatabases`, below, creates the role `test_application` and hands each test a `ConnectionString` for it. The test that
a policy holds is then two tenants, each of which sees its own rows. It is in [the tests](#the-tests).

## The Server

`compose.yaml`:

```yaml
name: test-postgres

services:
  postgres:
    image: postgres:17-alpine
    # Nothing is written to be kept. FOR TESTS ONLY: a server with these settings loses data.
    command: postgres -c fsync=off -c synchronous_commit=off -c full_page_writes=off -c max_connections=200
    environment:
      POSTGRES_PASSWORD: postgres
    tmpfs:
      - /var/lib/postgresql/data
    ports:
      - "127.0.0.1:54329:5432"
    healthcheck:
      # Over TCP: while the image sets itself up, its server answers on the socket only.
      test: ["CMD", "pg_isready", "-h", "127.0.0.1", "-U", "postgres"]
      interval: 2s
      timeout: 3s
      retries: 30
      start_period: 30s
      start_interval: 200ms
```

```sh
docker compose up --wait     # returns when the server takes connections
docker compose down          # and it is all gone
```

**These settings lose data.** `fsync=off`, `synchronous_commit=off`, `full_page_writes=off` and a data directory in memory
(`tmpfs`) are right for a server whose every database may be lost, and for no other. The port is its own, so that it does
not meet a PostgreSQL that you already run, and it is bound to this machine, as the password is no secret. From PostgreSQL
18 the image keeps its data under `/var/lib/postgresql`: mount the `tmpfs` there.

Measured with `postgres:17-alpine` and a template of 40 tables, each with a primary key and one more index, on a virtual
machine with 4 Arm Neoverse-V2 cores and 8 GB (Docker 29.10):

| | As above | With the settings of the image, on disk |
| --- | --- | --- |
| Server takes connections after `docker compose up` | 1.0 to 1.2 s | 1.6 to 2.4 s |
| `CREATE DATABASE … TEMPLATE`, one at a time (median) | 15 ms | 28 to 260 ms |
| The same, eight at a time, per database | 13 to 15 ms | 70 to 340 ms |

With the data on disk, what a database costs is what the disk costs, and here it varied tenfold from run to run.

## A Database For Each Test

The project of this guide holds a schema and its tests together; in yours the schema is in the application. Take the
packages of Goodb from your feed, as [getting started](../getting-started.md#install) says, and then:

```sh
dotnet new console -f net10.0 -o MyApp.Tests
cd MyApp.Tests
rm Program.cs
dotnet add package Goodb.Provider.PostgreSql --prerelease
dotnet add package TUnit --version 1.45.29
```

`notebook.goql`, a schema with a policy:

```goql
module notebook;

session tenant_id: Uuid;

@postgres::policy(tenant_id == session::tenant_id)
entity Note {
  id: Uuid @primary;
  tenant_id: Uuid;
  body: String;
}

mutation add_note(id: Uuid, body: String) {
  insert Note n {
    n.id = id
    n.tenant_id = session::tenant_id
    n.body = body
  }
}

query notes() {
  from n in Note
  order by n.body
  select n
}
```

`TestDatabases.cs`, to copy. It needs Npgsql, which comes with the provider:

```cs
using System.Globalization;
using Npgsql;

namespace MyApp.Tests;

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
```

What it does, and why:

- **The template** is made once for each run of the tests, so it is never that of an older schema. PostgreSQL refuses to
  copy a database that somebody is connected to, and a pool keeps connections after the work is done: the template takes
  no new connection, and the open ones are ended.
- **Two runs at once**, as two test projects of one `dotnet test`, have each their own number in the names of their
  databases and their own template.
- **A run that was killed** leaves its databases. Each run holds an advisory lock of its number while it lives, which the
  server frees when the process dies; the next run drops the databases of each number whose lock is free.
  The lock is that of one connection: a test that ends every connection of the server (`pg_terminate_backend` over all of
  `pg_stat_activity`) frees it, and another run then takes this one for dead.
- **Connections**: Npgsql has a pool for each connection string and each data source, here of at most 5, against
  `max_connections` of the server. A test that reaches its database through one factory holds at most 5; one that uses the
  `OwnerConnectionString` too, or a second factory, 5 more for each. With 200 there is room for some 38 full pools. If you
  see `too many clients already`, limit the tests that run at once (`--maximum-parallel-tests` for TUnit).
- **Roles belong to the server**, not to a database, so the role is created once and two runs may try at once. A policy
  with `to:` names a role that has to exist: create yours in `createSchema`, in the same way.
- **The grants** are those of an application that reads and writes every table. Where production grants less, put your
  `GRANT`s in the place of them. The history of migrations, in the schema `goodb`, is left out: with another
  `--history-schema`, change the name there.

### The Tests

`Databases.cs`, one `TestDatabases` for the run:

```csharp
using Goodb.Provider.PostgreSql;

namespace MyApp.Tests;

public static class Databases
{
    private static readonly Lazy<Task<TestDatabases>> Run = new(() =>
        TestDatabases.StartAsync(
            Environment.GetEnvironmentVariable("TEST_POSTGRES")
                ?? "Host=127.0.0.1;Port=54329;Username=postgres;Password=postgres",
            connectionString => GoodbPostgres.EnsureCreatedAsync(connectionString).AsTask()
        )
    );

    public static async Task<TestDatabase> CreateAsync() => await (await Run.Value).CreateAsync();

    [After(Assembly)]
    public static async Task StopAsync()
    {
        if (Run.IsValueCreated && Run.Value.IsCompletedSuccessfully)
        {
            await (await Run.Value).DisposeAsync();
        }
    }
}
```

`NoteTests.cs`:

```csharp
using Goodb.Provider.PostgreSql;
using MyApp.Tests.Notebook;

namespace MyApp.Tests;

public class NoteTests
{
    [Test]
    public async Task Each_tenant_sees_its_own_notes()
    {
        await using var database = await Databases.CreateAsync();
        await using var sessions = GoodbPostgres.CreateSessionFactory(database.ConnectionString);
        var school = new NotebookSessionValues { TenantId = Guid.NewGuid() };
        var other = new NotebookSessionValues { TenantId = Guid.NewGuid() };

        await using (var session = await sessions.OpenSessionAsync(school))
        {
            await session.AddNote(Guid.NewGuid(), "ours");
        }

        await using (var session = await sessions.OpenSessionAsync(other))
        {
            await session.AddNote(Guid.NewGuid(), "theirs");
        }

        await using (var session = await sessions.OpenSessionAsync(school))
        {
            var bodies = await session.Notes().Select(x => x.Body).ToListAsync();

            await Assert.That(string.Join(",", bodies)).IsEqualTo("ours");
        }

        await using (var session = await sessions.OpenSessionAsync(other))
        {
            var bodies = await session.Notes().Select(x => x.Body).ToListAsync();

            await Assert.That(string.Join(",", bodies)).IsEqualTo("theirs");
        }
    }
}
```

```sh
docker compose up --wait     # in the folder of compose.yaml
dotnet run
```

Each `[Test]` takes a database of its own, so the tests may run at once, and each database is gone when its test ends.
`database.OwnerConnectionString` is the superuser, to arrange what the application may not and to look at what the
policies hide.

### With Migrations

`EnsureCreatedAsync` makes the tables from the schema. A project that has [migrations](migrations.md) should test those
instead: they are what production runs, with their `sql` blocks. The engine has no public API, so run the tool, which
needs the `migrations` folder and no build. Install it from your feed (`dotnet tool install --global Goodb.Tool
--prerelease`), write the first migration (`goodb migration create --name init`), and give `StartAsync` this instead of
`EnsureCreatedAsync`:

```csharp
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace MyApp.Tests;

public static class Migrations
{
    public static async Task ApplyAsync(string connectionString)
    {
        var start = new ProcessStartInfo(
            "goodb",
            ["migration", "apply", "--migrations-dir", Folder()]
        )
        {
            // Not an argument: the connection string has a password.
            Environment = { ["GOODB_DB"] = connectionString },
        };

        using var apply = Process.Start(start)!;
        await apply.WaitForExitAsync();

        if (apply.ExitCode != 0)
        {
            throw new InvalidOperationException($"'goodb migration apply' ended with {apply.ExitCode}.");
        }
    }

    // Beside this file.
    private static string Folder([CallerFilePath] string thisFile = "") =>
        Path.Combine(Path.GetDirectoryName(thisFile)!, "migrations");
}
```

```csharp
connectionString => Migrations.ApplyAsync(connectionString)
```

A build with `ContinuousIntegrationBuild` and Source Link does not keep the path of the file that `[CallerFilePath]` asks
for. There, copy the folder to the output (`<None Include="migrations/**" CopyToOutputDirectory="PreserveNewest" />`) and
name it from `AppContext.BaseDirectory`.

## The Lighter Way: A Transaction For Each Test

Where one database for each test is more than you need, the tests may share a database and each undo what it did. Give
[the session over your connection](sessions-and-transactions.md#in-a-transaction-that-is-already-open) a transaction, and
do not commit it:

```csharp
await using var connection = new NpgsqlConnection(database.ConnectionString); // the role of the application
await connection.OpenAsync();
await using var transaction = await connection.BeginTransactionAsync();

// A session over a connection writes no session values: the test sets each, and Goodb compares them.
await using var setting = new NpgsqlCommand(
    "SELECT set_config('notebook.tenant_id', $1, true)",
    connection,
    transaction
);
setting.Parameters.Add(new NpgsqlParameter<string> { TypedValue = tenant.ToString() });
await setting.ExecuteNonQueryAsync();

await using var session = GoodbPostgres.CreateSession(
    connection,
    transaction,
    new NotebookSessionValues { TenantId = tenant }
);

await session.AddNote(Guid.NewGuid(), "not kept");
// Disposing the transaction without a commit rolls it back.
```

A schema without policies and `session::` needs neither the `set_config` nor the values. It does not do when:

- **the code under test commits** a transaction of its own, or calls `BeginTransactionAsync`, which such a session refuses
  (`JoinOrBeginTransactionAsync`, and a mutation with `with`, set a savepoint and work);
- **it uses more than one connection**, such as sessions that it opens from a factory, a background worker, or two
  transactions that meet in a lock: another connection does not see the rows of your transaction;
- **time matters**: `std::now()` is the time at which the transaction began, the same for the whole test;
- **keys matter**: a `@generated` key that was rolled back is not given again.

With session values, each statement that depends on them also costs one round trip more
([why](multi-tenancy.md#over-a-connection-that-sets-the-values-itself)).

## CI

The same `compose.yaml`, so that the server of CI is that of your machine. On GitHub Actions:

```yaml
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: 10.0.x
      - run: docker compose up --wait
        working-directory: MyApp.Tests
      - run: dotnet run
        working-directory: MyApp.Tests
```

A `services:` container is not used here. It takes the arguments of the server only through `command:`, which GitHub
documents for GitHub.com and not for Enterprise Server, and it would be a second description of the same server.

## Testcontainers

[Testcontainers](https://dotnet.testcontainers.org/modules/postgres/) is the other way to get the server: the tests start
it, and nothing has to run before them. `TestDatabases` takes its connection string.

```sh
dotnet add package Testcontainers.PostgreSql --version 4.14.0
```

```csharp
// Once for the run, and disposed after the TestDatabases.
var server = new PostgreSqlBuilder("postgres:17-alpine")
    .WithCommand("-c", "max_connections=200")
    .WithTmpfsMount("/var/lib/postgresql/data")
    .Build();
await server.StartAsync();

var connectionString = server.GetConnectionString();
```

Its builder for PostgreSQL turns `fsync`, `synchronous_commit` and `full_page_writes` off by itself: for tests only, as
above.

## SQLite

A database in memory costs nothing to make and needs no Docker, and it is a good test of an application **that runs on
SQLite**. It is no test of one that runs on PostgreSQL:

- **It has no policies.** `@postgres::policy` runs on SQLite **without the isolation**: every session reads and writes the
  rows of every tenant, and a test of isolation proves nothing.
- **It has other types.** A `Uuid`, a `Decimal` and a `DateTime` are kept as text, and what the two databases do with
  them differs ([queries and mutations](queries-and-mutations.md), [existing databases](existing-databases.md)).
- **It has other behaviour**: one writer at a time, no row locks (`for update`), no extensions.
