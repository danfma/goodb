using System.Threading;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Desk;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary><c>@index</c> and <c>@unique(where:)</c> (063), on the databases themselves.</summary>
public sealed class IndexConformanceTests
{
    private const string PostgreSqlNames =
        "SELECT indexname FROM pg_indexes WHERE schemaname = 'desk' AND tablename = 'ticket' "
        + "AND indexname <> 'ticket_pkey' ORDER BY indexname COLLATE \"C\"";

    private const string SqliteNames =
        "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'desk.ticket' "
        + "AND sql IS NOT NULL ORDER BY name";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Ignore_without_a_target_leaves_the_row_of_any_unique_key(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var first = await session.KeepTicket(1, "hall", "gala", "A");
        var sameKey = await session.KeepTicket(1, "yard", "fair", "B");
        var sameName = await session.KeepTicket(2, "hall", "gala", "C");
        var sameCode = await session.KeepTicket(3, "park", "show", "A");
        var fresh = await session.KeepTicket(4, "park", "show", "D");

        await Assert.That(first).IsEqualTo(1);
        await Assert.That(sameKey).IsNull();
        await Assert.That(sameName).IsNull();
        await Assert.That(sameCode).IsNull();
        await Assert.That(fresh).IsEqualTo(4);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_row_outside_a_partial_index_does_not_conflict_without_a_target(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.KeepTicket(1, "hall", "gala", "");
        await session.DeleteTicket(1, 100);

        var again = await session.KeepTicket(2, "hall", "gala", "");

        await Assert.That(again).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_ignored_insert_after_a_binding_gives_null(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var first = await session.KeepTicketOfNewOwner(7, 1, "hall", "gala", "A");
        var second = await session.KeepTicketOfNewOwner(8, 2, "hall", "gala", "B");

        await Assert.That(first!.Owner?.Id).IsEqualTo(7);
        await Assert.That(second).IsNull();
    }

    // Feature 055: an item meets the rows that are there and those of the items before it.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_leaves_out_each_item_that_conflicts_on_any_unique_key(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.KeepTicket(1, "hall", "gala", "A");

        var written = await session.KeepTickets([
            new(1, "yard", "fair", "B"),
            new(2, "hall", "gala", "C"),
            new(3, "park", "show", "A"),
            new(4, "park", "show", "D"),
            new(5, "park", "show", "E"),
            new(6, "pier", "ball", "D"),
        ]);

        await Assert.That(written).IsEqualTo(1);
        await Assert.That((await session.Ticket(4).SingleAsync()).Code).IsEqualTo("D");
        await Assert.That((await session.Ticket(1).SingleAsync()).Venue).IsEqualTo("hall");
        await Assert.That(await session.Ticket(5).AnyAsync()).IsFalse();
        await Assert.That(await session.Ticket(6).AnyAsync()).IsFalse();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_updates_the_rows_of_a_partial_unique_index(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.KeepTicket(1, "hall", "gala", "A");
        await session.KeepTicket(2, "yard", "fair", "B");
        await session.DeleteTicket(2, 100);

        var written = await session.ReopenNames([
            new(7, "hall", "gala", "C"),
            new(8, "yard", "fair", "D"),
        ]);

        await Assert.That(written).IsEqualTo(2);
        await Assert.That((await session.Ticket(1).SingleAsync()).OpenedOn).IsEqualTo(7);
        await Assert.That((await session.Ticket(2).SingleAsync()).OpenedOn).IsEqualTo(2);
        await Assert.That((await session.Ticket(8).SingleAsync()).OpenedOn).IsEqualTo(8);
        await Assert.That(await session.Ticket(7).AnyAsync()).IsFalse();
    }

    [Test]
    public async Task PostgreSql_has_every_index_of_the_schema()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        var names = await harness.RowsAsync(PostgreSqlNames);

        await Assert
            .That(string.Join(' ', names))
            .IsEqualTo(
                "ix_ticket_open ticket_code_key ticket_email_idx ticket_owner_id_idx "
                    + "ticket_tags_idx ticket_tenant_id_opened_on_idx ticket_venue_idx "
                    + "ticket_venue_name_key"
            );
    }

    [Test]
    public async Task Sqlite_has_every_index_but_those_of_PostgreSql()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        var names = await harness.RowsAsync(SqliteNames);

        await Assert
            .That(string.Join(' ', names))
            .IsEqualTo(
                "desk.ticket_code_key desk.ticket_email_idx desk.ticket_owner_id_idx "
                    + "desk.ticket_tenant_id_opened_on_idx desk.ticket_venue_name_key "
                    + "ix_ticket_open"
            );
    }

    [Test]
    [Arguments("postgres", PostgreSqlNames, "DROP INDEX desk.ix_ticket_open")]
    [Arguments("sqlite", SqliteNames, "DROP INDEX ix_ticket_open")]
    public async Task Creating_the_schema_again_adds_the_index_that_is_missing(
        string provider,
        string names,
        string drop
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var before = await harness.RowsAsync(names);
        await harness.ExecuteAsync(drop);

        if (provider == "postgres")
        {
            await GoodbPostgres.EnsureCreatedAsync(harness.ConnectionString);
        }
        else
        {
            await GoodbSqlite.EnsureCreatedAsync(harness.ConnectionString);
        }

        var after = await harness.RowsAsync(names);

        await Assert.That(string.Join(' ', after)).IsEqualTo(string.Join(' ', before));
    }

    // EnsureCreated must not acquire SHARE locks on existing tables when every index already exists (063).
    [Test]
    public async Task Second_ensure_created_does_not_wait_on_uncommitted_write_in_postgres()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var writer = await harness.Factory.OpenSessionAsync();

        await using var transaction = await writer.BeginTransactionAsync();
        await writer.OpenTicket(1, "hall", "row a", "one");

        // A wait for a lock fails in the server, however long the rest of the call takes on a busy machine.
        var waitingForNoLock = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Options = "-c lock_timeout=2s",
        }.ConnectionString;

        // Only against a test that hangs.
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await GoodbPostgres.EnsureCreatedAsync(waitingForNoLock, timeout.Token);

        await transaction.CommitAsync();

        var rows = await harness.RowsAsync(RowsOf("postgres"));

        await Assert.That(string.Join(' ', rows)).IsEqualTo("1");
    }

    // A role that does not own the tables passes EnsureCreated when every schema, table and index is already there.
    [Test]
    public async Task Non_owner_role_passes_ensure_created_when_nothing_is_missing_in_postgres()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        var role = "non_owner_" + Guid.NewGuid().ToString("N")[..8];
        var builder = new NpgsqlConnectionStringBuilder(harness.ConnectionString);

        await using (var admin = new NpgsqlConnection(harness.ConnectionString))
        {
            await admin.OpenAsync();
            await using var setup = admin.CreateCommand();

            setup.CommandText =
                $"CREATE ROLE \"{role}\" LOGIN PASSWORD 'secret'; "
                + $"GRANT CREATE ON DATABASE \"{builder.Database}\" TO \"{role}\"; "
                + $"DO $$ DECLARE s text; BEGIN "
                + $"FOR s IN SELECT nspname FROM pg_namespace WHERE nspname NOT LIKE 'pg_%' AND nspname <> 'information_schema' LOOP "
                + $"EXECUTE format('GRANT USAGE, CREATE ON SCHEMA %I TO %I', s, '{role}'); "
                + $"END LOOP; END $$;";

            await setup.ExecuteNonQueryAsync();
        }

        builder.Username = role;
        builder.Password = "secret";
        builder.Pooling = false;

        try
        {
            await GoodbPostgres.EnsureCreatedAsync(builder.ConnectionString);
        }
        finally
        {
            await using var admin = new NpgsqlConnection(harness.ConnectionString);
            await admin.OpenAsync();
            await using var cleanup = admin.CreateCommand();

            cleanup.CommandText =
                $"REVOKE ALL ON DATABASE \"{builder.Database}\" FROM \"{role}\"; "
                + $"DO $$ DECLARE s text; BEGIN "
                + $"FOR s IN SELECT nspname FROM pg_namespace WHERE nspname NOT LIKE 'pg_%' AND nspname <> 'information_schema' LOOP "
                + $"EXECUTE format('REVOKE ALL ON SCHEMA %I FROM %I', s, '{role}'); "
                + $"END LOOP; END $$; "
                + $"DROP ROLE IF EXISTS \"{role}\";";

            await cleanup.ExecuteNonQueryAsync();
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_partial_unique_index_refuses_a_repeat_only_among_the_rows_of_its_condition(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.OpenTicket(1, "hall", "row a", "one");

        await Assert
            .That(async () => await session.OpenTicket(2, "hall", "row a", "two"))
            .ThrowsException();

        await session.DeleteTicket(1, 100);
        await session.OpenTicket(3, "hall", "row a", "three");

        var rows = await harness.RowsAsync(RowsOf(provider));

        await Assert.That(string.Join(' ', rows)).IsEqualTo("1 3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Ignore_on_a_partial_index_leaves_the_row_of_the_condition(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var first = await session.ClaimName(1, "hall", "row a", "one");
        var repeated = await session.ClaimName(2, "hall", "row a", "two");
        await session.DeleteTicket(1, 100);
        var after = await session.ClaimName(3, "hall", "row a", "three");

        await Assert.That(first).IsNotNull();
        await Assert.That(repeated).IsNull();
        await Assert.That(after).IsNotNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Update_on_a_partial_index_changes_the_row_of_the_condition(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.ReopenName(1, "hall", "row a", "one");
        await session.DeleteTicket(1, 100);
        await session.ReopenName(2, "hall", "row a", "two");

        await session.ReopenName(3, "hall", "row a", "three");

        var rows = await harness.RowsAsync(RowsOf(provider, "id, opened_on"));

        await Assert.That(string.Join(", ", rows)).IsEqualTo("1 1, 2 3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Ignore_on_a_member_whose_index_is_partial_skips_the_rows_outside(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var first = await session.ClaimCode(1, "a", "");
        var outside = await session.ClaimCode(2, "b", "");
        var coded = await session.ClaimCode(3, "c", "c");
        var repeated = await session.ClaimCode(4, "d", "c");

        await Assert.That(first).IsNotNull();
        await Assert.That(outside).IsNotNull();
        await Assert.That(coded).IsNotNull();
        await Assert.That(repeated).IsNull();
    }

    // The table is empty, so PostgreSQL is told not to prefer reading all of it.
    [Test]
    [Arguments(
        "postgres",
        "SELECT id FROM desk.ticket WHERE tenant_id = 1 ORDER BY opened_on DESC",
        "ticket_tenant_id_opened_on_idx"
    )]
    [Arguments("postgres", "SELECT id FROM desk.ticket WHERE status = 'open'", "ix_ticket_open")]
    [Arguments(
        "sqlite",
        "SELECT id FROM \"desk.ticket\" WHERE tenant_id = 1 ORDER BY opened_on DESC",
        "desk.ticket_tenant_id_opened_on_idx"
    )]
    [Arguments("sqlite", "SELECT id FROM \"desk.ticket\" WHERE status = 'open'", "ix_ticket_open")]
    public async Task The_database_reads_by_the_index(string provider, string query, string index)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        var explain =
            provider == "postgres"
                ? "SET enable_seqscan = off; EXPLAIN " + query
                : "EXPLAIN QUERY PLAN " + query;

        var plan = await harness.RowsAsync(explain);

        await Assert.That(string.Join('\n', plan)).Contains(index);
    }

    private static string RowsOf(string provider, string columns = "id")
    {
        var table = provider == "postgres" ? "desk.ticket" : "\"desk.ticket\"";

        return $"SELECT {columns} FROM {table} ORDER BY id";
    }
}
