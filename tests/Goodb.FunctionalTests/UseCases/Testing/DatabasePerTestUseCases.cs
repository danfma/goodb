using Goodb.FunctionalTests.Domain.Notebook;
using Goodb.FunctionalTests.Infra;
using Goodb.Provider.PostgreSql;
using Goodb.Testing.PostgreSql;
using Npgsql;

namespace Goodb.FunctionalTests.UseCases.Testing;

/// <summary>What <c>docs/guides/testing.md</c> says of one database for each test.</summary>
public class DatabasePerTestUseCases
{
    [Test]
    public async Task Two_databases_in_use_at_once_do_not_see_each_other()
    {
        await using var first = await Databases.CreateAsync();
        await using var second = await Databases.CreateAsync();
        var tenant = Guid.NewGuid();

        await Task.WhenAll(
            AddNoteAsync(first.ConnectionString, tenant, "first"),
            AddNoteAsync(second.ConnectionString, tenant, "second")
        );

        await Assert.That(await NotesAsync(first.ConnectionString, tenant)).IsEqualTo("first");
        await Assert.That(await NotesAsync(second.ConnectionString, tenant)).IsEqualTo("second");
    }

    [Test]
    public async Task A_policy_holds_with_the_role_of_the_application()
    {
        await using var database = await Databases.CreateAsync();
        var school = Guid.NewGuid();
        var other = Guid.NewGuid();

        await AddNoteAsync(database.ConnectionString, school, "ours");
        await AddNoteAsync(database.ConnectionString, other, "theirs");

        await Assert.That(await NotesAsync(database.ConnectionString, school)).IsEqualTo("ours");
        await Assert.That(await NotesAsync(database.ConnectionString, other)).IsEqualTo("theirs");
    }

    [Test]
    public async Task A_superuser_passes_over_the_policy_and_Goodb_refuses_it()
    {
        await using var database = await Databases.CreateAsync();
        await AddNoteAsync(database.ConnectionString, Guid.NewGuid(), "ours");
        await AddNoteAsync(database.ConnectionString, Guid.NewGuid(), "theirs");

        // SQL that is not Goodb's reads every tenant, without a word.
        await Assert.That(await CountAsync(database.OwnerConnectionString)).IsEqualTo(2);

        await Assert
            .That(async () => await NotesAsync(database.OwnerConnectionString, Guid.NewGuid()))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("is not held by the policy");
    }

    [Test]
    public async Task The_owner_of_a_table_passes_over_the_policy_and_Goodb_refuses_it()
    {
        await using var database = await Databases.CreateAsync();
        await AddNoteAsync(database.ConnectionString, Guid.NewGuid(), "ours");
        await AddNoteAsync(database.ConnectionString, Guid.NewGuid(), "theirs");

        await ExecuteAsync(
            database.OwnerConnectionString,
            $"ALTER TABLE notebook.note OWNER TO {TestDatabases.ApplicationRole}"
        );

        await Assert.That(await CountAsync(database.ConnectionString)).IsEqualTo(2);

        await Assert
            .That(async () => await NotesAsync(database.ConnectionString, Guid.NewGuid()))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("is not held by the policy");
    }

    [Test]
    public async Task A_database_is_gone_when_it_is_disposed()
    {
        await using var database = await Databases.CreateAsync();
        var name = new NpgsqlConnectionStringBuilder(database.ConnectionString).Database!;

        // A session that is open, and a connection that a pool keeps, do not hold the database.
        await AddNoteAsync(database.ConnectionString, Guid.NewGuid(), "kept in the pool");
        await using var open = new NpgsqlConnection(database.ConnectionString);
        await open.OpenAsync();

        await database.DisposeAsync();

        await Assert.That(await ExistsAsync(name)).IsFalse();
    }

    [Test]
    public async Task The_databases_of_a_run_that_was_killed_are_dropped_by_the_next()
    {
        var server = await PostgresServer.ConnectionStringAsync();
        await using var killed = await TestDatabases.StartAsync(server, CreateSchemaAsync);
        await using var left = await killed.CreateAsync();
        var name = new NpgsqlConnectionStringBuilder(left.ConnectionString).Database!;

        await using var running = await TestDatabases.StartAsync(server, CreateSchemaAsync);
        await using var kept = await running.CreateAsync();

        // What the server sees of a process that died: the connection that held the lock of the run is gone.
        await TerminateRunAsync(name);
        // Held until here: a run that nothing refers to is collected, and its connection closed, at any moment.
        GC.KeepAlive(killed);
        await using var next = await TestDatabases.StartAsync(server, CreateSchemaAsync);

        // Another test that starts at the same moment may be the one that drops it.
        await Assert
            .That(async () => await ExistsAsync(name))
            .Eventually(x => x.IsFalse(), TimeSpan.FromSeconds(30));

        await Assert.That(await CountAsync(kept.OwnerConnectionString)).IsEqualTo(0);
    }

    [Test]
    public async Task A_schema_that_fails_says_why_and_leaves_its_template_to_the_next_run()
    {
        var server = await PostgresServer.ConnectionStringAsync();
        var template = string.Empty;

        await Assert
            .That(async () =>
                await TestDatabases.StartAsync(
                    server,
                    connectionString =>
                    {
                        template = new NpgsqlConnectionStringBuilder(connectionString).Database!;

                        throw new NotSupportedException("The schema is wrong.");
                    }
                )
            )
            .Throws<NotSupportedException>()
            .WithMessageContaining("The schema is wrong.");

        await using var next = await TestDatabases.StartAsync(server, CreateSchemaAsync);

        // Another test that starts at the same moment may be the one that drops it.
        await Assert
            .That(async () => await ExistsAsync(template))
            .Eventually(x => x.IsFalse(), TimeSpan.FromSeconds(30));
    }

    [Test]
    public async Task A_template_that_a_pool_still_holds_is_copied()
    {
        var server = await PostgresServer.ConnectionStringAsync();
        await using var open = new NpgsqlConnection();

        await using var databases = await TestDatabases.StartAsync(
            server,
            async connectionString =>
            {
                await CreateSchemaAsync(connectionString);
                open.ConnectionString = connectionString;
                await open.OpenAsync();
            }
        );

        await using var database = await databases.CreateAsync();

        await Assert.That(await CountAsync(database.OwnerConnectionString)).IsEqualTo(0);
    }

    [Test]
    public async Task A_transaction_that_is_rolled_back_leaves_nothing()
    {
        await using var database = await Databases.CreateAsync();
        var tenant = Guid.NewGuid();

        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();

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

            await Assert.That(await session.Notes().CountAsync()).IsEqualTo(1);

            await Assert
                .That(async () => await session.BeginTransactionAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await CountAsync(database.OwnerConnectionString)).IsEqualTo(0);
    }

    private static Task CreateSchemaAsync(string connectionString) =>
        GoodbPostgres.EnsureCreatedAsync(connectionString).AsTask();

    private static async Task AddNoteAsync(string connectionString, Guid tenant, string body)
    {
        await using var sessions = GoodbPostgres.CreateSessionFactory(connectionString);

        await using var session = await sessions.OpenSessionAsync(
            new NotebookSessionValues { TenantId = tenant }
        );

        await session.AddNote(Guid.NewGuid(), body);
    }

    private static async Task<string> NotesAsync(string connectionString, Guid tenant)
    {
        await using var sessions = GoodbPostgres.CreateSessionFactory(connectionString);

        await using var session = await sessions.OpenSessionAsync(
            new NotebookSessionValues { TenantId = tenant }
        );

        var bodies = await session.Notes().Select(x => x.Body).ToListAsync();

        return string.Join(",", bodies);
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var command = dataSource.CreateCommand(sql);

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountAsync(string connectionString)
    {
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var command = dataSource.CreateCommand("SELECT count(*) FROM notebook.note");

        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<bool> ExistsAsync(string database)
    {
        await using var dataSource = NpgsqlDataSource.Create(
            await PostgresServer.ConnectionStringAsync()
        );

        await using var command = dataSource.CreateCommand(
            "SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = $1)"
        );

        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = database });

        return (bool)(await command.ExecuteScalarAsync())!;
    }

    // The lock of a run is the number in the names of its databases.
    private static async Task TerminateRunAsync(string database)
    {
        var key = Convert.ToInt64(database.Split('_')[1], 16);

        await using var dataSource = NpgsqlDataSource.Create(
            await PostgresServer.ConnectionStringAsync()
        );

        await using var command = dataSource.CreateCommand(
            """
            SELECT pg_terminate_backend(pid, 5000) FROM pg_locks
             WHERE locktype = 'advisory' AND ((classid::bigint << 32) | objid::bigint) = $1
            """
        );

        command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = key });

        var terminated = await command.ExecuteScalarAsync();

        await Assert.That(terminated is true).IsTrue();
    }
}
