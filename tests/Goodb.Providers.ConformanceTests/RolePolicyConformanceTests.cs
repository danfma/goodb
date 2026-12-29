using System.Data.Common;
using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Outbox;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Goodb.Providers.ConformanceTests;

// Feature 065: a policy for a role.
public sealed class RolePolicyConformanceTests
{
    private const string Refusal = "has a policy, and the session holds no";

    private static readonly Guid North = OutboxDatabase.North;

    private static readonly Guid South = OutboxDatabase.South;

    // Named apart, since the analyzer refuses a constant array as an argument.
    private static T[] IdsOf<T>(params T[] ids) => ids;

    private static async Task<List<int>> MessageIdsAsync(ISession session)
    {
        var ids = new List<int>();

        await foreach (var message in session.OutboxMessages())
        {
            ids.Add(message.Id);
        }

        return ids;
    }

    private static async Task<List<int>> EventIdsAsync(ISession session)
    {
        var ids = new List<int>();

        await foreach (var found in session.OutboxEvents())
        {
            ids.Add(found.Id);
        }

        return ids;
    }

    private static async Task<string[]> SentAsync(OutboxDatabase database) =>
        [
            .. await database.RowsAsOwnerAsync(
                "SELECT id FROM outbox.message WHERE sent ORDER BY id"
            ),
        ];

    [Test]
    public async Task The_application_reads_its_tenant_and_the_dispatcher_every_one()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var app = database.Factory(await database.RoleAsync());
        var dispatcher = database.Factory(await database.RoleAsync("outbox_dispatcher"));

        await using var held = await app.OpenSessionAsync(OutboxDatabase.ValuesOf(North));
        await using var free = await dispatcher.OpenSessionAsync();

        await Assert.That(await MessageIdsAsync(held)).IsEquivalentTo(IdsOf(1));
        await Assert.That(await MessageIdsAsync(free)).IsEquivalentTo(IdsOf(1, 101));
        await Assert.That((await free.GetAsync(new MessageKey(101)))!.Body).IsEqualTo("south");
        await Assert.That(await held.GetAsync(new MessageKey(101))).IsNull();
    }

    // The key of a reference is in the row, so the policy of its target is not met (009 FR-013c).
    [Test]
    public async Task The_dispatcher_reads_the_key_of_a_tenant_whose_entity_it_may_not_read()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var app = database.Factory(await database.RoleAsync());
        var dispatcher = database.Factory(await database.RoleAsync("outbox_dispatcher"));

        await using var held = await app.OpenSessionAsync(OutboxDatabase.ValuesOf(North));
        await using var free = await dispatcher.OpenSessionAsync();

        var all = await free.OutboxJobs().ToListAsync();
        var ofSouth = await free.OutboxJobsOf(South).ToListAsync();
        var own = await held.OutboxJobs().ToListAsync();
        var none = await held.OutboxJobsOf(South).ToListAsync();

        await Assert
            .That(all.Select(x => (x.Id, x.TenantId)))
            .IsEquivalentTo([(1, North), (101, South)]);
        await Assert.That(ofSouth.Select(x => x.Id)).IsEquivalentTo(IdsOf(101));
        await Assert.That(own.Select(x => x.Id)).IsEquivalentTo(IdsOf(1));
        await Assert.That(none).IsEmpty();

        await Assert
            .That(async () => await free.OutboxJobTenants().ToListAsync())
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);
    }

    [Test]
    public async Task Several_results_are_held_to_every_policy_and_role_of_their_tables()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var app = database.Factory(await database.RoleAsync());
        var dispatcher = database.Factory(await database.RoleAsync("outbox_dispatcher"));

        await using var held = await app.OpenSessionAsync(OutboxDatabase.ValuesOf(North));
        await using var bare = await app.OpenSessionAsync();
        await using var free = await dispatcher.OpenSessionAsync();

        var own = await held.OutboxSummary();
        var all = await free.OutboxSummary();

        await Assert.That(own.Ids).IsEquivalentTo(IdsOf(1));
        await Assert.That(own.Jobs).IsEqualTo(1);
        await Assert.That(all.Ids).IsEquivalentTo(IdsOf(1, 101));
        await Assert.That(all.Jobs).IsEqualTo(2);

        await Assert
            .That(async () => await bare.OutboxSummary())
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);

        // One of its two tables is not open to the role.
        await Assert
            .That(async () => await free.OutboxSummaryWithTenants())
            .Throws<InvalidOperationException>()
            .WithMessageContaining("'outbox.Tenant' " + Refusal);

        await Assert
            .That(async () => await free.OutboxSummaryOfSession())
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task The_application_without_values_is_refused_and_writes_nothing()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var app = database.Factory(await database.RoleAsync());
        await using var session = await app.OpenSessionAsync();

        await Assert
            .That(async () => await MessageIdsAsync(session))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(
                "'outbox.Message' has a policy, and the session holds no OutboxSessionValues: open it with "
            );

        await Assert
            .That(async () => await session.OutboxMarkSent(1))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);

        await Assert
            .That(async () => await session.OutboxNoteAndSend(1, "planted"))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);

        await Assert
            .That(async () => await session.GetAsync(new MessageKey(1)))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);

        await Assert.That(await SentAsync(database)).IsEmpty();

        await Assert
            .That(await database.RowsAsOwnerAsync("SELECT id FROM outbox.journal"))
            .IsEmpty();
    }

    // A name and a condition are free texts, and must not be read as two of them on the way to the database.
    [Test]
    public async Task A_policy_whose_texts_hold_control_characters_is_known_as_written()
    {
        await using var database = await OutboxDatabase.CreateAsync();

        await database.ExecuteAsOwnerAsync(
            """
            CREATE TABLE outbox.odd (id integer PRIMARY KEY);
            ALTER TABLE outbox.odd ENABLE ROW LEVEL SECURITY;
            CREATE POLICY odd_policy ON outbox.odd USING (false);
            COMMENT ON POLICY odd_policy ON outbox.odd IS 'goodb: false';
            CREATE POLICY U&"a\0001b" ON outbox.odd TO outbox_dispatcher USING (true);
            COMMENT ON POLICY U&"a\0001b" ON outbox.odd IS E'goodb: \x01';
            GRANT SELECT ON outbox.odd TO outbox_dispatcher;
            """
        );

        var table = new PolicedTable(
            "outbox.odd",
            "outbox.Odd",
            "odd_policy",
            HoldsEverywhere: false,
            typeof(OutboxSessionValues),
            "goodb: false"
        )
        {
            RolePolicies =
            [
                new RolePolicy(
                    "a\u0001b",
                    ["outbox_dispatcher"],
                    "goodb: \u0001",
                    ReadsValues: false
                ),
            ],
        };

        await using var dataSource = GoodbPostgres.CreateDataSource(
            await database.RoleAsync("outbox_dispatcher")
        );

        await using var session = await dataSource.OpenAsync();

        await Assert
            .That(async () =>
                await session.ExecuteAsync(
                    new AdmittedStatement(
                        new PreparedStatement("SELECT id FROM outbox.odd")
                        {
                            PolicedTables = [table],
                        },
                        []
                    )
                )
            )
            .ThrowsNothing();
    }

    // The question of the role fails with an invalid text too, which says which table was refused.
    [Test]
    public async Task A_failure_of_the_statement_is_not_taken_for_a_refusal()
    {
        await using var database = await OutboxDatabase.CreateAsync();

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

        var table = new PolicedTable(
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

        var login = await database.RoleAsync("outbox_dispatcher");
        await using var dataSource = GoodbPostgres.CreateDataSource(login);

        await using var session = await dataSource.OpenAsync();

        var statement = new PreparedStatement(
            "SELECT CAST(concat('goodb:left:0:', body) AS integer) FROM outbox.texts"
        )
        {
            PolicedTables = [table],
        };

        await Assert
            .That(async () => await session.ExecuteAsync(new AdmittedStatement(statement, [])))
            .Throws<PostgresException>();

        await Assert
            .That(async () =>
                await session
                    .QueryAsync(
                        new AdmittedStatement(statement, []),
                        static x => x.GetValue<int>(0)
                    )
                    .FirstOrDefaultAsync()
            )
            .Throws<PostgresException>();

        await using var batching = await database.Factory(login).OpenSessionAsync();
        var batch = new StatementBatch();
        batch.AddCount(statement);
        batch.AddCount(statement);

        await Assert
            .That(async () => await batching.ExecuteBatchAsync(batch))
            .Throws<PostgresException>();
    }

    // As any call that fails in a unit of work: it is not committed.
    [Test]
    public async Task A_refusal_in_a_transaction_of_Goodb_keeps_it_from_being_committed()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var app = database.Factory(await database.RoleAsync());
        await using var session = await app.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.OutboxAddNote(1, "before");

            await Assert
                .That(async () => await session.OutboxMarkSent(1))
                .Throws<InvalidOperationException>()
                .WithMessageContaining(Refusal);

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await session.OutboxAddNote(2, "after");

        await Assert
            .That(await database.RowsAsOwnerAsync("SELECT id FROM outbox.journal ORDER BY id"))
            .IsEquivalentTo(IdsOf("2"));
    }

    [Test]
    public async Task The_dispatcher_locks_and_skips_over_the_table()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var dispatcher = database.Factory(await database.RoleAsync("outbox_dispatcher"));
        var other = database.Factory(await database.RoleAsync("outbox_dispatcher"));

        await using var first = await dispatcher.OpenSessionAsync();
        await using var second = await other.OpenSessionAsync();
        await using var firstWork = await first.BeginTransactionAsync();
        await using var secondWork = await second.BeginTransactionAsync();

        var taken = new List<int>();
        var left = new List<int>();

        await foreach (var message in first.OutboxPending(1))
        {
            taken.Add(message.Id);
        }

        await foreach (var message in second.OutboxPending(5))
        {
            left.Add(message.Id);
        }

        await first.OutboxMarkSent(taken.Single());
        await firstWork.CommitAsync();
        await secondWork.CommitAsync();

        await Assert.That(taken).IsEquivalentTo(IdsOf(1));
        await Assert.That(left).IsEquivalentTo(IdsOf(101));
        await Assert.That(await SentAsync(database)).IsEquivalentTo(IdsOf("1"));
    }

    [Test]
    public async Task The_dispatcher_writes_every_tenant_but_reads_no_value()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var dispatcher = database.Factory(await database.RoleAsync("outbox_dispatcher"));
        await using var session = await dispatcher.OpenSessionAsync();

        await session.OutboxAddOf(2, South, "from the dispatcher");

        // The tenant that the member would take from the session, and the one the unit reads, are of no session.
        await Assert
            .That(async () => await session.OutboxAdd(3, "no tenant"))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("holds no OutboxSessionValues");

        await Assert
            .That(async () => await session.OutboxMessagesOfSession().ToListAsync())
            .Throws<InvalidOperationException>()
            .WithMessageContaining("holds no OutboxSessionValues");

        await Assert
            .That(await database.RowsAsOwnerAsync("SELECT id FROM outbox.message ORDER BY id"))
            .IsEquivalentTo(IdsOf("1", "2", "101"));
    }

    [Test]
    public async Task One_pool_with_two_roles_answers_each_statement_for_the_role_of_the_moment()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var connection = await database.RoleAsync(
            "outbox_dispatcher",
            withInherit: "FALSE",
            maxPoolSize: 1
        );

        var builder = new NpgsqlSlimDataSourceBuilder(connection);
        builder.EnableArrays();
        await using var dataSource = builder.Build();
        await using var sessions = GoodbPostgres.CreateSessionFactory(dataSource);

        async Task RunOnThePoolAsync(string sql)
        {
            await using var raw = await dataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand(sql, raw);
            await command.ExecuteNonQueryAsync();
        }

        async Task<List<int>> ReadAsync()
        {
            await using var session = await sessions.OpenSessionAsync();

            return await MessageIdsAsync(session);
        }

        await Assert.That(async () => await ReadAsync()).Throws<InvalidOperationException>();

        await RunOnThePoolAsync("SET ROLE outbox_dispatcher");
        await Assert.That(await ReadAsync()).IsEquivalentTo(IdsOf(1, 101));

        await RunOnThePoolAsync("RESET ROLE");

        await Assert
            .That(async () => await ReadAsync())
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);
    }

    [Test]
    public async Task A_role_that_inherits_the_role_of_the_policy_passes()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var sessions = database.Factory(await database.RoleAsync("outbox_dispatcher"));
        await using var session = await sessions.OpenSessionAsync();

        await Assert.That(await MessageIdsAsync(session)).IsEquivalentTo(IdsOf(1, 101));
    }

    [Test]
    public async Task A_member_that_does_not_inherit_is_held_as_the_application()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var sessions = database.Factory(
            await database.RoleAsync("outbox_dispatcher", withInherit: "FALSE")
        );

        await using var without = await sessions.OpenSessionAsync();

        await Assert
            .That(async () => await MessageIdsAsync(without))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);
    }

    [Test]
    public async Task A_role_that_no_policy_holds_is_not_let_through_without_values()
    {
        await using var database = await OutboxDatabase.CreateAsync();

        var sessions = database.Factory(
            database.OwnerConnection,
            new PostgreSqlOptions { DangerouslyAllowRoleThatBypassesPolicies = true }
        );

        await using var session = await sessions.OpenSessionAsync();

        await Assert
            .That(async () => await MessageIdsAsync(session))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);
    }

    // The truth table: the general condition OR that of the role.
    [Test]
    public async Task A_narrower_condition_of_a_role_adds_to_the_general_one()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var relay = database.Factory(await database.RoleAsync("outbox_relay"));

        await using var without = await relay.OpenSessionAsync();
        await using var north = await relay.OpenSessionAsync(OutboxDatabase.ValuesOf(North));

        await Assert.That(await EventIdsAsync(without)).IsEquivalentTo(IdsOf(1, 101));
        await Assert.That(await EventIdsAsync(north)).IsEquivalentTo(IdsOf(1, 2, 101));
    }

    [Test]
    public async Task A_role_whose_policy_reads_a_value_has_to_give_it()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var auditor = database.Factory(await database.RoleAsync("outbox_relay_auditor"));

        await using var without = await auditor.OpenSessionAsync();

        await using var audit = await auditor.OpenSessionAsync(
            OutboxDatabase.ValuesOf(North, South)
        );

        await Assert
            .That(async () => await EventIdsAsync(without))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);

        await Assert.That(await EventIdsAsync(audit)).IsEquivalentTo(IdsOf(1, 2, 101, 102));
    }

    [Test]
    public async Task A_session_over_an_own_connection_lets_the_dispatcher_through()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var dispatcher = await database.RoleAsync("outbox_dispatcher");

        await using var connection = new NpgsqlConnection(dispatcher);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var session = GoodbPostgres.CreateSession(connection, transaction);

        await Assert.That(await MessageIdsAsync(session)).IsEquivalentTo(IdsOf(1, 101));
        await Assert.That(await session.OutboxMarkSent(101)).IsEqualTo(1);

        await transaction.CommitAsync();

        await Assert.That(await SentAsync(database)).IsEquivalentTo(IdsOf("101"));
    }

    [Test]
    public async Task A_refusal_over_an_own_connection_leaves_its_transaction_usable()
    {
        await using var database = await OutboxDatabase.CreateAsync();

        await using var connection = new NpgsqlConnection(await database.RoleAsync());
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var session = GoodbPostgres.CreateSession(connection, transaction);

        await Assert
            .That(async () => await session.OutboxMarkSent(1))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("over your own connection holds no session values");

        await Assert
            .That(async () => await MessageIdsAsync(session))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);

        await using var command = new NpgsqlCommand("SELECT 1", connection, transaction);
        await Assert.That(await command.ExecuteScalarAsync()).IsEqualTo(1);

        await transaction.CommitAsync();

        await Assert.That(await SentAsync(database)).IsEmpty();
    }

    [Test]
    [Arguments("ALTER POLICY dispatcher_all ON outbox.message TO PUBLIC")]
    [Arguments("ALTER POLICY dispatcher_all ON outbox.message TO outbox_dispatcher, outbox_relay")]
    [Arguments("DROP POLICY dispatcher_all ON outbox.message")]
    [Arguments(
        "DROP POLICY dispatcher_all ON outbox.message; CREATE POLICY dispatcher_all ON outbox.message "
            + "TO outbox_dispatcher USING (true)"
    )]
    public async Task A_policy_of_a_role_that_is_not_that_of_the_schema_is_refused(string change)
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await database.ExecuteAsOwnerAsync(change);

        var app = database.Factory(await database.RoleAsync());
        await using var session = await app.OpenSessionAsync(OutboxDatabase.ValuesOf(North));

        await Assert
            .That(async () => await MessageIdsAsync(session))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("dispatcher_all");
    }

    [Test]
    public async Task A_policy_that_the_schema_does_not_declare_is_refused_with_the_way_to_declare_it()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await database.ExecuteAsOwnerAsync(
            "CREATE POLICY by_hand ON outbox.message TO outbox_dispatcher USING (true)"
        );

        var dispatcher = database.Factory(await database.RoleAsync("outbox_dispatcher"));
        await using var session = await dispatcher.OpenSessionAsync();

        await Assert
            .That(async () => await MessageIdsAsync(session))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("to:");
    }

    // What OR asks of the general condition: a setting that nobody set raises nothing.
    [Test]
    public async Task A_setting_that_is_not_set_reads_as_null()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await using var connection = new NpgsqlConnection(database.OwnerConnection);
        await connection.OpenAsync();

        async Task<object?> AskAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);

            return await command.ExecuteScalarAsync();
        }

        await Assert
            .That(async () => await AskAsync("SELECT current_setting('outbox.never')"))
            .Throws<PostgresException>();

        await Assert
            .That(await AskAsync("SELECT current_setting('outbox.never', true)"))
            .IsEqualTo(DBNull.Value);

        await AskAsync("BEGIN; SELECT set_config('outbox.once', 'x', true); COMMIT");

        await Assert
            .That(await AskAsync("SELECT current_setting('outbox.once', true)"))
            .IsEqualTo("");

        await Assert
            .That(
                await AskAsync(
                    "SELECT NULLIF(current_setting('outbox.once', true), '')::uuid IS NULL"
                )
                    is true
            )
            .IsTrue();
    }

    // SQLite has no roles: a session without values is refused there as before.
    [Test]
    public async Task SQLite_is_as_before()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var without = await harness.Factory.OpenSessionAsync();

        await using var session = await harness.Factory.OpenSessionAsync(
            OutboxDatabase.ValuesOf(North)
        );

        await session.OutboxAdd(1, "north");
        await session.OutboxAddOf(101, South, "south");

        await Assert.That(await MessageIdsAsync(session)).IsEquivalentTo(IdsOf(1, 101));

        await Assert
            .That(async () => await MessageIdsAsync(without))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);
    }

    // What EnsureCreatedAsync asks the database for is read from here: the binding says nothing of it a second time.
    [Test]
    public async Task The_binding_of_a_table_gives_its_policies_of_roles()
    {
        var roles = EntityBindings.Get<Event>().PolicedTable!.RolePolicies.SelectMany(x => x.Roles);

        await Assert
            .That(roles)
            .IsEquivalentTo(["outbox_relay", "outbox_auditor", "outbox_relay_auditor"]);
    }

    // A server of its own, since the roles are of the whole server and the others have them.
    [Test]
    public async Task A_role_that_is_not_there_refuses_the_schema_before_anything_changes()
    {
        await using var server = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await server.StartAsync();

        await Assert
            .That(async () => await GoodbPostgres.EnsureCreatedAsync(server.GetConnectionString()))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("ORM523: The database has no role");

        await using var connection = new NpgsqlConnection(server.GetConnectionString());
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_namespace WHERE nspname = 'outbox'",
            connection
        );

        await Assert.That((long)(await command.ExecuteScalarAsync())!).IsEqualTo(0L);
    }
}
