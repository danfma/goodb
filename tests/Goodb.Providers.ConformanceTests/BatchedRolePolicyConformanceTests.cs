using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Outbox;
using Goodb.Providers.ConformanceTests.Schema.Periods;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Each statement of a batch (053) is held by the policies of its tables as it is alone (041, 065).</summary>
public sealed class BatchedRolePolicyConformanceTests
{
    private const string Refusal = "has a policy, and the session holds no";

    private const string Question = "SELECT CASE WHEN pg_catalog.row_security_active";

    private static readonly Guid North = OutboxDatabase.North;

    // The values of another module: the session holds none for the tables of the outbox.
    private static readonly PeriodsSessionValues OtherValues = new() { Window = "open" };

    [Test]
    public async Task A_role_of_two_policies_without_values_writes_both_tables_in_one_round_trip()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var role = await DispatcherAndRelayAsync(database);
        await using var relay = StallingRelay.To(role);
        var sessions = database.Factory(relay.Through(role));
        await using var session = await sessions.OpenSessionAsync();
        await session.OutboxAddPair(5, 5, North);
        relay.CountTrips();

        await session.OutboxAddPair(6, 6, North);

        // The statements of the block in one trip, and its COMMIT after their answers were read (070).
        await Assert.That(relay.Trips).IsEqualTo(2);
        await Assert.That(await PairsAsync(database)).IsEqualTo("messages:5,6 events:5,6");
    }

    // The first table lets the dispatcher through, the second does not.
    [Test]
    public async Task A_refusal_of_the_second_table_keeps_the_first_statement_from_running()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await CountInsertsOfMessagesAsync(database);
        var sessions = database.Factory(await database.RoleAsync("outbox_dispatcher"));
        await using var session = await sessions.OpenSessionAsync();

        await Assert
            .That(async () => await session.OutboxAddPair(5, 5, North))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("'outbox.Event' " + Refusal);

        await Assert.That(await PairsAsync(database)).IsEqualTo("messages: events:");
        await Assert.That(await InsertsOfMessagesAsync(database)).IsEqualTo("0");
    }

    [Test]
    public async Task A_refusal_in_a_transaction_of_the_application_leaves_it_usable()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await CountInsertsOfMessagesAsync(database);

        await using var connection = new NpgsqlConnection(
            await database.RoleAsync("outbox_dispatcher")
        );

        await connection.OpenAsync();

        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await using var session = GoodbPostgres.CreateSession(connection, transaction);
            await session.OutboxAddNote(1, "before");

            await Assert
                .That(async () => await session.OutboxAddPair(5, 5, North))
                .Throws<InvalidOperationException>()
                .WithMessageContaining("'outbox.Event' has a policy");

            await session.OutboxAddNote(2, "after");
            await transaction.CommitAsync();
        }

        await Assert.That(await PairsAsync(database)).IsEqualTo("messages: events:");
        await Assert.That(await InsertsOfMessagesAsync(database)).IsEqualTo("0");

        await Assert
            .That(await database.RowsAsOwnerAsync("SELECT id FROM outbox.journal ORDER BY id"))
            .IsEquivalentTo((string[])["1", "2"]);
    }

    [Test]
    public async Task A_batch_that_passes_in_a_transaction_of_the_application_is_kept_by_its_commit()
    {
        await using var database = await OutboxDatabase.CreateAsync();

        await using var connection = new NpgsqlConnection(await DispatcherAndRelayAsync(database));
        await connection.OpenAsync();

        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await using var session = GoodbPostgres.CreateSession(connection, transaction);
            await session.OutboxAddPair(5, 5, North);
            await transaction.CommitAsync();
        }

        await Assert.That(await PairsAsync(database)).IsEqualTo("messages:5 events:5");
    }

    // The release of the savepoint of the question stands behind the statements, and is not one of them.
    [Test]
    public async Task Each_statement_is_counted_in_front_of_the_release_of_the_savepoint()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var table = await TextsForTheDispatcherAsync(database);

        await using var connection = new NpgsqlConnection(
            await database.RoleAsync("outbox_dispatcher")
        );

        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var session = GoodbPostgres.CreateSession(connection, transaction);
        var batch = new StatementBatch();

        var first = batch.AddCount(Sending("id = 1", table));
        var both = batch.AddCount(Sending("id IN (1, 101)", table));
        await session.ExecuteBatchAsync(batch);

        await Assert.That((first.RowsAffected, both.RowsAffected)).IsEqualTo((1, 2));
    }

    [Test]
    public async Task A_refused_batch_keeps_a_transaction_of_Goodb_from_being_committed()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var sessions = database.Factory(await database.RoleAsync("outbox_dispatcher"));
        await using var session = await sessions.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        await Assert
            .That(async () => await session.OutboxAddPair(5, 5, North))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);

        await Assert
            .That(async () => await transaction.CommitAsync())
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task A_session_with_values_writes_the_rows_of_its_tenant_and_no_other()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var sessions = database.Factory(await database.RoleAsync());

        await using var session = await sessions.OpenSessionAsync(OutboxDatabase.ValuesOf(North));

        await session.OutboxAddOwnPair(5, 5);

        await Assert
            .That(async () => await session.OutboxAddPair(6, 6, OutboxDatabase.South))
            .Throws<PostgresException>()
            .WithMessageContaining("row-level security");

        await Assert.That(await PairsAsync(database)).IsEqualTo("messages:5 events:5");

        await Assert
            .That(
                await database.RowsAsOwnerAsync(
                    "SELECT tenant_id FROM outbox.message WHERE id = 5 UNION ALL "
                        + "SELECT tenant_id FROM outbox.event WHERE id = 5"
                )
            )
            .IsEquivalentTo((string[])[North.ToString(), North.ToString()]);
    }

    // The tables are left to the role, which has to be asked although the session sends settings.
    [Test]
    public async Task A_session_with_the_values_of_another_module_is_refused()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await CountInsertsOfMessagesAsync(database);
        var sessions = database.Factory(await database.RoleAsync());
        await using var session = await sessions.OpenSessionAsync(OtherValues);

        await Assert
            .That(async () => await session.OutboxAddPair(5, 5, North))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("'outbox.Message' " + Refusal);

        await Assert.That(await InsertsOfMessagesAsync(database)).IsEqualTo("0");
    }

    [Test]
    public async Task A_role_that_no_policy_holds_writes_nothing_without_values()
    {
        await using var database = await OutboxDatabase.CreateAsync();

        var sessions = database.Factory(
            database.OwnerConnection,
            new PostgreSqlOptions { DangerouslyAllowRoleThatBypassesPolicies = true }
        );

        await using var session = await sessions.OpenSessionAsync();

        await Assert
            .That(async () => await session.OutboxAddPair(5, 5, North))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);

        await Assert.That(await PairsAsync(database)).IsEqualTo("messages: events:");
    }

    [Test]
    public async Task The_settings_go_once_and_each_table_is_asked_once_in_front_of_the_statements()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var log = new RecordedLog();

        var sent = await SentByAsync(
            await DispatcherAndRelayAsync(database),
            log,
            async session => await session.OutboxAddPair(5, 5, North)
        );

        await Assert
            .That(Positions(sent, "set_config(", Question, "INSERT INTO"))
            .IsEqualTo("set_config(:1 SELECT CASE:1 INSERT INTO:2");

        await Assert.That(Count(sent, "pg_catalog.row_security_active(")).IsEqualTo(2);
    }

    [Test]
    public async Task A_table_of_two_statements_is_asked_once()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var log = new RecordedLog();

        var sent = await SentByAsync(
            await DispatcherAndRelayAsync(database),
            log,
            async session => await session.OutboxAddTwoMessages(5, 6, North)
        );

        await Assert.That(Count(sent, "pg_catalog.row_security_active(")).IsEqualTo(1);
    }

    // The question of the role fails with an invalid text too, which says which table was refused.
    [Test]
    public async Task A_failure_of_a_later_statement_is_not_taken_for_a_refusal()
    {
        await using var database = await OutboxDatabase.CreateAsync();

        var table = await TextsForTheDispatcherAsync(database);

        var sessions = database.Factory(await database.RoleAsync("outbox_dispatcher"));
        await using var session = await sessions.OpenSessionAsync();
        var batch = new StatementBatch();

        batch.AddCount(new PreparedStatement("SELECT 1") { PolicedTables = [table] });

        batch.AddRow(
            new PreparedStatement(
                "SELECT CAST(concat('goodb:left:0:', body) AS integer) FROM outbox.texts"
            )
            {
                PolicedTables = [table],
            },
            static x => x.GetValue<int>(0)
        );

        await Assert
            .That(async () => await session.ExecuteBatchAsync(batch))
            .Throws<PostgresException>();
    }

    // The session refused it before it sent anything, so it may run again.
    [Test]
    public async Task A_batch_that_the_session_refused_to_send_may_run_again()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var sessions = database.Factory(await database.RoleAsync());
        await using var session = await sessions.OpenSessionAsync();
        var batch = new StatementBatch();
        batch.AddCount(new PreparedStatement("SELECT 1") { LocksRows = true });

        await Assert
            .That(async () => await session.ExecuteBatchAsync(batch))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("locks rows");

        await using var transaction = await session.BeginTransactionAsync();

        await Assert.That(async () => await session.ExecuteBatchAsync(batch)).ThrowsNothing();
    }

    // The role is asked for in the batch, so the database has seen it.
    [Test]
    public async Task A_batch_that_the_database_refused_is_not_sent_again()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var table = await TextsForTheDispatcherAsync(database);
        var sessions = database.Factory(await database.RoleAsync());
        await using var without = await sessions.OpenSessionAsync();
        await using var with = await sessions.OpenSessionAsync(OutboxDatabase.ValuesOf(North));
        var batch = new StatementBatch();
        batch.AddCount(new PreparedStatement("SELECT 1") { PolicedTables = [table] });

        await Assert
            .That(async () => await without.ExecuteBatchAsync(batch))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);

        await Assert
            .That(async () => await with.ExecuteBatchAsync(batch))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("already been sent");
    }

    // What Npgsql says that it sent in the batch of the call.
    private static async Task<string> SentByAsync(
        string connection,
        RecordedLog log,
        Func<ISession, Task> call
    )
    {
        var builder = new NpgsqlSlimDataSourceBuilder(connection);
        builder.EnableArrays();
        builder.UseLoggerFactory(log);
        await using var dataSource = builder.Build();
        await using var sessions = GoodbPostgres.CreateSessionFactory(dataSource);
        await using var session = await sessions.OpenSessionAsync(OtherValues);

        // The first use of a table asks the database of its policies, on its own.
        await session.OutboxMessages().ToListAsync();
        await session.OutboxEvents().ToListAsync();
        log.Clear();

        await call(session);

        // Npgsql says it twice, before and after.
        return log.Entries.Single(x => x.Event.Name == "BatchExecutionCompleted").Message;
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    // How often each part is there, in the order in which each is first met.
    private static string Positions(string text, params string[] parts) =>
        string.Join(
            " ",
            parts
                .OrderBy(x => text.IndexOf(x, StringComparison.Ordinal))
                .Select(x => $"{string.Join(' ', x.Split(' ').Take(2))}:{Count(text, x)}")
        );

    private static async Task<string> DispatcherAndRelayAsync(OutboxDatabase database)
    {
        var connection = await database.RoleAsync("outbox_dispatcher");
        var role = new NpgsqlConnectionStringBuilder(connection).Username;
        await database.ExecuteAsOwnerAsync($"GRANT outbox_relay TO {role} WITH INHERIT TRUE");

        return connection;
    }

    // A table of its own, whose policy of a role lets only the dispatcher through without values.
    private static async Task<PolicedTable> TextsForTheDispatcherAsync(OutboxDatabase database)
    {
        await database.ExecuteAsOwnerAsync(
            """
            CREATE TABLE outbox.texts (body text);
            INSERT INTO outbox.texts VALUES ('no number');
            ALTER TABLE outbox.texts ENABLE ROW LEVEL SECURITY;
            CREATE POLICY texts_policy ON outbox.texts USING (false);
            COMMENT ON POLICY texts_policy ON outbox.texts IS 'goodb: false';
            CREATE POLICY texts_all ON outbox.texts TO outbox_dispatcher USING (true);
            COMMENT ON POLICY texts_all ON outbox.texts IS 'goodb: true';
            GRANT SELECT ON outbox.texts TO outbox_dispatcher;
            """
        );

        return new PolicedTable(
            "outbox.texts",
            "outbox.Texts",
            "texts_policy",
            HoldsEverywhere: false,
            typeof(OutboxSessionValues),
            "goodb: false"
        )
        {
            RolePolicies =
            [
                new RolePolicy(
                    "texts_all",
                    ["outbox_dispatcher"],
                    "goodb: true",
                    ReadsValues: false
                ),
            ],
        };
    }

    private static PreparedStatement Sending(string which, PolicedTable left) =>
        new($"UPDATE outbox.message SET sent = true WHERE {which}") { PolicedTables = [left] };

    // A sequence is not rolled back: it tells whether a statement ran, although nothing of it was kept.
    private static Task CountInsertsOfMessagesAsync(OutboxDatabase database) =>
        database.ExecuteAsOwnerAsync(
            """
            CREATE SEQUENCE outbox.inserted;
            CREATE FUNCTION outbox.count_insert() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
                AS 'BEGIN PERFORM nextval(''outbox.inserted''); RETURN NEW; END';
            CREATE TRIGGER count_insert BEFORE INSERT ON outbox.message
                FOR EACH ROW EXECUTE FUNCTION outbox.count_insert();
            """
        );

    private static async Task<string> InsertsOfMessagesAsync(OutboxDatabase database) =>
        (
            await database.RowsAsOwnerAsync(
                "SELECT CASE WHEN is_called THEN last_value ELSE 0 END FROM outbox.inserted"
            )
        )[0];

    // The rows that the tests add, beside those that the database starts with.
    private static async Task<string> PairsAsync(OutboxDatabase database)
    {
        var messages = await database.RowsAsOwnerAsync(
            "SELECT id FROM outbox.message WHERE id IN (5, 6) ORDER BY id"
        );

        var events = await database.RowsAsOwnerAsync(
            "SELECT id FROM outbox.event WHERE id IN (5, 6) ORDER BY id"
        );

        return $"messages:{string.Join(",", messages)} events:{string.Join(",", events)}";
    }
}
