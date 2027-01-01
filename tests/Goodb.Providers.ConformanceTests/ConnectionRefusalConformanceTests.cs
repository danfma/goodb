using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Outbox;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// What is asked in the batch of a statement over the connection of the application (041, 067, 099): an answer that is no
/// keeps the statement from running, says what it says when it is asked alone, and leaves the transaction as it was.
/// </summary>
public sealed class ConnectionRefusalConformanceTests
{
    private const string TenantSetting = TenantApplication.Tenant;

    private const string FailedTransaction = "25P02";

    private const string InsufficientPrivilege = "42501";

    private static readonly Guid North = IsolatedSchool.North;

    private static readonly Guid South = IsolatedSchool.South;

    // A session of a factory asks alone, so its message is the one to keep.
    [Test]
    [Arguments("DROP POLICY pupil_policy ON isolation.pupil")]
    [Arguments("ALTER TABLE isolation.pupil DISABLE ROW LEVEL SECURITY")]
    [Arguments("COMMENT ON POLICY pupil_policy ON isolation.pupil IS 'goodb: other'")]
    [Arguments("CREATE POLICY mine ON isolation.pupil USING (true)")]
    [Arguments("ALTER TABLE isolation.pupil RENAME TO pupil_of_before")]
    public async Task A_table_that_is_not_held_is_refused_with_the_message_of_the_question_alone(
        string change
    )
    {
        await using var school = await SeededAsync();

        await CountUpdatesAsync(school);
        await school.ExecuteAsOwnerAsync(change);
        var alone = await MessageOfAsync(school, x => x.IsolatedRename(1, "taken").AsTask());

        await using var application = await BeginAsync(school);

        await application.ExecuteAsync(
            $"INSERT INTO isolation.lesson (id, tenant_id, title) VALUES (50, '{North}', 'mine')"
        );

        await using var session = application.Session(North);

        var refusals = new[]
        {
            await RefusalOf(async () => await session.IsolatedRename(1, "taken")),
            await RefusalOf(async () => await session.IsolatedPupils().ToListAsync()),
            await RefusalOf(async () => await session.GetAsync(new PupilKey(1))),
        };

        await Assert.That(refusals[0]).IsEqualTo(alone);
        await Assert.That(refusals[1]).IsEqualTo(alone);
        await Assert.That(refusals[2]).IsEqualTo(alone);
        await Assert.That(await UpdatesAsync(school)).IsEqualTo("0");

        // What the application wrote before is there, and the session goes on.
        await session.IsolatedAddLesson(51, "after");
        await application.Transaction.CommitAsync();

        await Assert
            .That(
                await school.RowsAsOwnerAsync(
                    "SELECT id FROM isolation.lesson WHERE id IN (50, 51) ORDER BY id"
                )
            )
            .IsEquivalentTo((string[])["50", "51"]);
    }

    [Test]
    public async Task A_role_that_no_policy_holds_is_refused_with_the_message_of_the_question_alone()
    {
        await using var school = await SeededAsync();

        await using var alone = GoodbPostgres.CreateSessionFactory(school.OwnerConnection);

        await using var factorySession = await alone.OpenSessionAsync(
            IsolatedSchool.ValuesOf(North)
        );

        var expected = await RefusalOf(async () => await factorySession.IsolatedRename(1, "taken"));

        await using var application = await TenantApplication.BeginAsync(
            school.OwnerConnection,
            North
        );

        await using var session = application.Session(North);
        var refusal = await RefusalOf(async () => await session.IsolatedRename(1, "taken"));
        await application.Transaction.CommitAsync();

        await Assert.That(refusal).IsEqualTo(expected);
        await Assert.That(refusal).Contains("is not held by the policy");
        await Assert.That(await NameOfFirstAsync(school)).IsEqualTo("pupil 1");
    }

    [Test]
    [Arguments("ALTER VIEW isolation.pupil_card RESET (security_invoker)")]
    [Arguments("DROP VIEW isolation.pupil_card CASCADE")]
    public async Task A_view_that_is_not_held_is_refused_with_the_message_of_the_question_alone(
        string change
    )
    {
        await using var school = await SeededAsync();

        await school.ExecuteAsOwnerAsync(change);
        var alone = await MessageOfAsync(school, x => x.IsolatedCards().ToListAsync<PupilCard>());
        await using var application = await BeginAsync(school);
        await using var session = application.Session(North);

        var refusal = await RefusalOf(async () =>
            await session.IsolatedCards().ToListAsync<PupilCard>()
        );

        await Assert.That(refusal).IsEqualTo(alone);
        await Assert.That(refusal).Contains("\"isolation\".\"pupil_card\"");
        await Assert.That(await session.GetAsync(new PupilKey(1))).IsNotNull();
    }

    // The policy of a role (065), of which the table has one beside that of every role.
    [Test]
    [Arguments("DROP POLICY dispatcher_all ON outbox.message")]
    [Arguments("COMMENT ON POLICY dispatcher_all ON outbox.message IS 'goodb: other'")]
    [Arguments("ALTER POLICY dispatcher_all ON outbox.message TO outbox_relay")]
    public async Task A_policy_of_a_role_that_is_not_held_is_refused_with_the_message_of_the_question_alone(
        string change
    )
    {
        await using var database = await OutboxDatabase.CreateAsync();

        await database.ExecuteAsOwnerAsync(change);
        var role = await database.RoleAsync();

        await using var factorySession = await database
            .Factory(role)
            .OpenSessionAsync(OutboxDatabase.ValuesOf(North));

        var alone = await RefusalOf(async () => await factorySession.OutboxMarkSent(1));

        await using var application = await TenantApplication.BeginAsync(role);
        await application.SetAsync("outbox.tenant_id", North.ToString());
        await application.SetAsync("outbox.audit_tenant", North.ToString());

        await using var session = GoodbPostgres.CreateSession(
            application.Connection,
            application.Transaction,
            OutboxDatabase.ValuesOf(North)
        );

        var refusal = await RefusalOf(async () => await session.OutboxMarkSent(1));
        await application.Transaction.CommitAsync();

        await Assert.That(refusal).IsEqualTo(alone);
        await Assert.That(refusal).Contains("dispatcher_all");

        await Assert
            .That(await database.RowsAsOwnerAsync("SELECT id FROM outbox.message WHERE sent"))
            .IsEmpty();
    }

    // The policy is asked about first, as when each is asked alone.
    [Test]
    public async Task Of_a_policy_and_a_value_that_are_both_wrong_the_policy_is_named()
    {
        await using var school = await SeededAsync();
        await school.ExecuteAsOwnerAsync("DROP POLICY pupil_policy ON isolation.pupil");
        await using var application = await BeginAsync(school);
        await application.SetAsync(TenantSetting, South.ToString());
        await using var session = application.Session(North);

        var refusal = await RefusalOf(async () => await session.IsolatedRename(1, "taken"));

        await Assert.That(refusal).Contains("does not have row level security with the policy");
    }

    // Of the three tables of the statement the last one is not held: the others are found held, and it is asked again.
    [Test]
    public async Task What_is_refused_is_asked_again_and_what_is_held_is_kept()
    {
        await using var school = await SeededAsync();
        await school.ExecuteAsOwnerAsync("ALTER TABLE isolation.lesson DISABLE ROW LEVEL SECURITY");
        await using var relay = StallingRelay.To(school.ApplicationConnection);

        await using var application = await TenantApplication.BeginAsync(
            relay.Through(school.ApplicationConnection),
            North
        );

        await using var session = application.Session(North);

        var first = await RefusalOf(async () => await session.IsolatedMarks().ToListAsync());
        var second = await RefusalOf(async () => await session.IsolatedMarks().ToListAsync());

        await school.ExecuteAsOwnerAsync("ALTER TABLE isolation.lesson ENABLE ROW LEVEL SECURITY");
        relay.CountTrips();
        var marks = await session.IsolatedMarks().ToListAsync();

        await Assert.That(first).Contains("\"isolation\".\"lesson\"");
        await Assert.That(second).IsEqualTo(first);
        await Assert.That(marks.Count).IsEqualTo(1);
        await Assert.That(relay.Trips).IsEqualTo(1);

        // Once found held it is not asked again in this session, as before.
        var role = new NpgsqlConnectionStringBuilder(school.ApplicationConnection).Username;
        await school.ExecuteAsOwnerAsync($"ALTER ROLE {role} BYPASSRLS");

        await Assert.That(async () => await session.IsolatedMarks().ToListAsync()).ThrowsNothing();
    }

    // Another connection repairs the policy after the batch was refused and before the question is asked again.
    [Test]
    public async Task What_is_repaired_before_it_is_asked_again_is_refused_and_not_run()
    {
        await using var school = await SeededAsync();
        await CountUpdatesAsync(school);
        await school.ExecuteAsOwnerAsync("ALTER TABLE isolation.pupil DISABLE ROW LEVEL SECURITY");
        await using var relay = StallingRelay.To(school.ApplicationConnection);

        await using var application = await TenantApplication.BeginAsync(
            relay.Through(school.ApplicationConnection),
            North
        );

        await using var session = application.Session(North);
        relay.Stall();
        var call = RefusalOf(async () => await session.IsolatedRename(1, "taken"));

        await WaitUntilAsync(
            school,
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() "
                + "AND state = 'idle in transaction (aborted)'"
        );

        // The refused batch holds no lock on the table: its savepoint failed.
        await school.ExecuteAsOwnerAsync("ALTER TABLE isolation.pupil ENABLE ROW LEVEL SECURITY");
        relay.Resume();
        var refusal = await call;

        await Assert.That(refusal).Contains("The statement was not run. Run it again.");
        await Assert.That(refusal).DoesNotContain(North.ToString());
        await Assert.That(await UpdatesAsync(school)).IsEqualTo("0");

        await session.IsolatedRename(1, "again");
        await application.Transaction.CommitAsync();

        await Assert.That(await NameOfFirstAsync(school)).IsEqualTo("again");
    }

    // Not an answer: the question itself cannot be asked.
    [Test]
    public async Task A_question_that_fails_for_another_reason_gives_the_error_of_the_database()
    {
        await using var school = await SeededAsync();

        await school.ExecuteAsOwnerAsync(
            "REVOKE EXECUTE ON FUNCTION pg_catalog.current_setting(text, boolean) FROM PUBLIC"
        );

        await using var application = await BeginAsync(school);
        await using var session = application.Session(North);

        var failure = await Assert
            .That(async () => await session.IsolatedRename(1, "taken"))
            .Throws<PostgresException>();

        await Assert.That(failure!.SqlState).IsEqualTo(InsufficientPrivilege);

        // As after any statement that fails: nothing was refused, so nothing is undone.
        var next = await Assert
            .That(async () => await application.ExecuteAsync("SELECT 1"))
            .Throws<PostgresException>();

        await Assert.That(next!.SqlState).IsEqualTo(FailedTransaction);
        await Assert.That(await NameOfFirstAsync(school)).IsEqualTo("pupil 1");
    }

    // A savepoint of the same name, as one that a cancelled call left, is not gone back to.
    [Test]
    public async Task A_transaction_that_had_failed_before_stays_failed()
    {
        await using var school = await SeededAsync();
        await using var application = await BeginAsync(school);
        await application.ExecuteAsync("SAVEPOINT goodb_ask");

        await Assert
            .That(async () => await application.ExecuteAsync("SELECT 1 / 0"))
            .Throws<PostgresException>();

        await using var session = application.Session(North);

        for (var i = 0; i < 2; i++)
        {
            var failure = await Assert
                .That(async () => await session.IsolatedRename(1, "taken"))
                .Throws<PostgresException>();

            await Assert.That(failure!.SqlState).IsEqualTo(FailedTransaction);
        }
    }

    [Test]
    public async Task A_savepoint_of_the_application_with_the_same_name_is_left_as_it_was()
    {
        await using var school = await SeededAsync();
        await using var application = await BeginAsync(school);
        await application.ExecuteAsync("SAVEPOINT goodb_ask");
        await using var session = application.Session(North);

        await session.IsolatedRename(1, "undone");
        await application.SetAsync(TenantSetting, South.ToString());
        await RefusalOf(async () => await session.IsolatedRename(1, "taken"));
        await application.ExecuteAsync("ROLLBACK TO SAVEPOINT goodb_ask");
        await application.Transaction.CommitAsync();

        await Assert.That(await NameOfFirstAsync(school)).IsEqualTo("pupil 1");
    }

    // PostgreSQL slows down past 64 subtransactions with an id in one transaction. The savepoint is released before the
    // statement writes, so the row is of the transaction itself.
    [Test]
    public async Task A_statement_that_writes_takes_no_subtransaction()
    {
        await using var school = await SeededAsync();
        await using var application = await BeginAsync(school);
        await using var session = application.Session(North);
        await session.IsolatedRename(1, "first");
        await session.IsolatedAddPupil(2, "second", 0);

        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM isolation.pupil WHERE xmin::text = (pg_current_xact_id()::text::bigint % 4294967296)::text",
            application.Connection,
            application.Transaction
        );

        await Assert.That(await command.ExecuteScalarAsync()).IsEqualTo(2L);
    }

    [Test]
    public async Task A_failure_of_the_statement_with_the_text_of_a_marker_is_no_refusal()
    {
        await using var school = await SeededAsync();
        await using var application = await BeginAsync(school);
        await using var session = application.Session(North);

        foreach (var marker in (string[])["goodb:setting:0:", "goodb:held:0:", "goodb:left:0:"])
        {
            await application.ExecuteAsync("SAVEPOINT mine");
            var batch = new StatementBatch();

            batch.AddRow(
                new SqlStatement($"SELECT CAST(pg_catalog.concat('{marker}') AS integer)")
                {
                    UnitReadsSessionValues = true,
                },
                static x => x.GetValue<int>(0)
            );

            await Assert
                .That(async () => await session.ExecuteBatchAsync(batch))
                .Throws<PostgresException>();

            await application.ExecuteAsync("ROLLBACK TO SAVEPOINT mine");
        }
    }

    [Test]
    public async Task Statements_that_the_driver_prepared_are_refused_too()
    {
        await using var school = await SeededAsync();

        var preparing = new NpgsqlConnectionStringBuilder(school.ApplicationConnection)
        {
            MaxAutoPrepare = 20,
            AutoPrepareMinUsages = 1,
        };

        await using var application = await TenantApplication.BeginAsync(
            preparing.ConnectionString,
            North
        );

        await using var session = application.Session(North);

        // Past the five runs after which the server may keep one plan for every value.
        for (var i = 0; i < 8; i++)
        {
            await session.IsolatedRename(1, $"name {i}");
        }

        await application.SetAsync(TenantSetting, South.ToString());
        var refusal = await RefusalOf(async () => await session.IsolatedRename(1, "taken"));
        await application.SetAsync(TenantSetting, North.ToString());

        await Assert.That(refusal).Contains($"'{TenantSetting}' is different");
        await Assert.That((await session.GetAsync(new PupilKey(1)))!.Name).IsEqualTo("name 7");
    }

    [Test]
    public async Task A_transaction_for_reading_alone_is_asked_and_refused_as_any_other()
    {
        await using var school = await SeededAsync();
        await using var connection = new NpgsqlConnection(school.ApplicationConnection);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await ExecuteAsync(connection, "SET TRANSACTION READ ONLY");

        await ExecuteAsync(
            connection,
            $"SELECT set_config('{TenantSetting}', '{North}', true), set_config('{TenantApplication.Clearance}', '1', true)"
        );

        await using var session = GoodbPostgres.CreateSession(
            connection,
            transaction,
            IsolatedSchool.ValuesOf(North)
        );

        var before = await session.GetAsync(new PupilKey(1));
        await ExecuteAsync(connection, $"SELECT set_config('{TenantSetting}', '{South}', true)");
        var refusal = await RefusalOf(async () => await session.GetAsync(new PupilKey(1)));
        await ExecuteAsync(connection, $"SELECT set_config('{TenantSetting}', '{North}', true)");
        var after = await session.GetAsync(new PupilKey(1));

        await Assert.That(before).IsNotNull();
        await Assert.That(refusal).Contains($"'{TenantSetting}' is different");
        await Assert.That(after).IsNotNull();
    }

    // The transaction is one that the session began on the connection (119).
    [Test]
    public async Task A_transaction_for_reading_alone_of_the_session_takes_the_questions_too()
    {
        await using var database = await OutboxDatabase.CreateAsync();

        await using var connection = new NpgsqlConnection(
            await database.RoleAsync("outbox_dispatcher")
        );

        await connection.OpenAsync();
        await using var session = GoodbPostgres.CreateSession(connection);
        var options = new SessionTransactionOptions { IsReadOnly = true };
        await using var transaction = await session.BeginTransactionAsync(options);

        var messages = await session.OutboxMessages().ToListAsync();
        var refusal = await RefusalOf(async () => await session.OutboxEvents().ToListAsync());

        // The transaction did not fail in the database.
        await Assert.That(messages.Count).IsEqualTo(2);
        await Assert.That(refusal).Contains("'outbox.Event' has a policy");
        await Assert.That(async () => await ExecuteAsync(connection, "SELECT 1")).ThrowsNothing();
    }

    // The connection is in a transaction that the session was not given: the policies are asked alone, as no savepoint
    // can be set where there may be no transaction.
    [Test]
    public async Task Without_a_transaction_a_refusal_ends_none_that_Goodb_was_not_told_of()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await database.ExecuteAsOwnerAsync("DROP POLICY dispatcher_all ON outbox.message");

        await using var connection = new NpgsqlConnection(
            await database.RoleAsync("outbox_dispatcher")
        );

        await connection.OpenAsync();
        await ExecuteAsync(connection, "BEGIN");
        await using var session = GoodbPostgres.CreateSession(connection);

        var refusal = await RefusalOf(async () => await session.OutboxMarkSent(1));

        await Assert.That(refusal).Contains("dispatcher_all");
        await Assert.That(async () => await ExecuteAsync(connection, "SELECT 1")).ThrowsNothing();
        await ExecuteAsync(connection, "ROLLBACK");
    }

    // What is thrown holds the failure of the server nowhere, and a log of the application no value.
    [Test]
    public async Task A_refusal_of_a_value_holds_no_value_anywhere()
    {
        await using var school = await SeededAsync();

        // The server then writes the parameters into the context of its failures.
        await school.ExecuteAsOwnerAsync(
            "DO $$ BEGIN EXECUTE format('ALTER DATABASE %I SET log_parameter_max_length_on_error = -1', "
                + "current_database()); END $$"
        );

        await using var application = await BeginAsync(school);
        await application.SetAsync(TenantSetting, South.ToString());
        await using var session = application.Session(North);

        var refusal = await Assert
            .That(async () => await session.IsolatedRename(1, "taken"))
            .Throws<InvalidOperationException>();

        await Assert.That(refusal!.InnerException).IsNull();
        await Assert.That(refusal.ToString()).DoesNotContain(North.ToString());
        await Assert.That(refusal.ToString()).DoesNotContain(South.ToString());
    }

    private static async Task<IsolatedSchool> SeededAsync()
    {
        var school = await IsolatedSchool.CreateAsync();
        await school.SeedAsync();

        return school;
    }

    private static Task<TenantApplication> BeginAsync(IsolatedSchool school) =>
        TenantApplication.BeginAsync(school.ApplicationConnection, North);

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    // A factory of its own: the one of the school has found its tables held.
    private static async Task<string> MessageOfAsync(
        IsolatedSchool school,
        Func<ISession, Task> call
    )
    {
        await using var sessions = GoodbPostgres.CreateSessionFactory(school.ApplicationConnection);

        await using var session = await sessions.OpenSessionAsync(IsolatedSchool.ValuesOf(North));

        return await RefusalOf(() => call(session));
    }

    private static async Task<string> RefusalOf(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (InvalidOperationException refusal)
        {
            return refusal.Message;
        }

        return "nothing was refused";
    }

    private static async Task WaitUntilAsync(IsolatedSchool school, string count)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        while ((await school.RowsAsOwnerAsync(count))[0] == "0")
        {
            await Task.Delay(20, limit.Token);
        }
    }

    private static async Task<string> NameOfFirstAsync(IsolatedSchool school) =>
        (await school.RowsAsOwnerAsync("SELECT name FROM isolation.pupil WHERE id = 1"))[0];

    // Of the statement and not of its rows, and a sequence is not rolled back: it tells whether one ran.
    private static Task CountUpdatesAsync(IsolatedSchool school) =>
        school.ExecuteAsOwnerAsync(
            """
            CREATE SEQUENCE isolation.updated;

            CREATE FUNCTION isolation.count_update() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
                AS 'BEGIN PERFORM nextval(''isolation.updated''); RETURN NULL; END';
            CREATE TRIGGER count_update BEFORE UPDATE ON isolation.pupil
                FOR EACH STATEMENT EXECUTE FUNCTION isolation.count_update();
            """
        );

    private static async Task<string> UpdatesAsync(IsolatedSchool school) =>
        (
            await school.RowsAsOwnerAsync(
                "SELECT CASE WHEN is_called THEN last_value ELSE 0 END FROM isolation.updated"
            )
        )[0];
}
