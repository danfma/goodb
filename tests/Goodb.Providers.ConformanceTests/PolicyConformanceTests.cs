using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

// Feature 041: a tenant reads and writes its own rows alone. Each test seeds two tenants.
public sealed class PolicyConformanceTests
{
    private static readonly Guid North = IsolatedSchool.North;

    private static readonly Guid South = IsolatedSchool.South;

    // Named apart, since the analyzer refuses a constant array as an argument.
    private static T[] IdsOf<T>(params T[] ids) => ids;

    private static async Task<IsolatedSchool> SeededAsync()
    {
        var school = await IsolatedSchool.CreateAsync();
        await school.SeedAsync();

        return school;
    }

    private static async Task<List<T>> ListAsync<T>(IAsyncEnumerable<T> rows)
    {
        var list = new List<T>();

        await foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    // What the next session of the connection reads, which the value of the one before must not reach.
    private static async Task AssertSouthReadsItsOwnAsync(IsolatedSchool school)
    {
        await using var session = await school.OpenAsync(South);
        var pupils = await ListAsync(session.IsolatedPupils());

        await Assert.That(pupils.Select(x => x.Id)).IsEquivalentTo(IdsOf(101));
    }

    private static async Task<string[]> PupilsAsync(IsolatedSchool school) =>
        [
            .. await school.RowsAsOwnerAsync(
                "SELECT id, name, credits FROM isolation.pupil ORDER BY id"
            ),
        ];

    [Test]
    public async Task A_read_gives_the_rows_of_the_tenant_alone()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(North);

        var all = await ListAsync(session.IsolatedPupils());
        var bySession = await ListAsync(session.IsolatedPupilsOfSession());
        var own = await session.GetAsync(new PupilKey(1));
        var other = await session.GetAsync(new PupilKey(101));

        await Assert.That(all.Select(x => x.Id)).IsEquivalentTo(IdsOf(1));
        await Assert.That(bySession.Select(x => x.Id)).IsEquivalentTo(IdsOf(1));
        await Assert.That(own!.TenantId).IsEqualTo(North);
        await Assert.That(other).IsNull();
    }

    [Test]
    public async Task Shapes_joins_collections_aggregates_and_subqueries_stay_within_the_tenant()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(South);

        var report = await ListAsync(session.IsolatedReport());
        var marks = await ListAsync(session.IsolatedMarks());
        var joined = await ListAsync(session.IsolatedJoined());
        var totals = await ListAsync(session.IsolatedTotals());
        var graded = await ListAsync(session.IsolatedGraded(5));

        await Assert.That(report.Single().Name).IsEqualTo("pupil 101");
        await Assert.That(report.Single().Marks.Single().Lesson.Title).IsEqualTo("lesson 101");
        await Assert.That(marks.Single().Pupil.Name).IsEqualTo("pupil 101");
        await Assert.That(joined.Single().Mark).IsEqualTo(101);
        await Assert.That(totals.Single().Id).IsEqualTo(101);
        await Assert.That(totals.Single().Marks).IsEqualTo(1);
        await Assert.That(totals.Single().Pupils).IsEqualTo(1);
        await Assert.That(totals.Single().Credits).IsEqualTo(1010);
        await Assert.That(graded.Select(x => x.Id)).IsEquivalentTo(IdsOf(101));
    }

    [Test]
    public async Task An_insert_takes_the_tenant_of_the_session_and_no_other()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(North);

        await session.IsolatedAddPupil(2, "second", 0);

        await Assert
            .That(async () => await session.IsolatedAddPupilOf(102, South, "planted"))
            .Throws<PostgresException>();

        var tenants = await school.RowsAsOwnerAsync(
            "SELECT tenant_id::text FROM isolation.pupil WHERE id IN (2, 102)"
        );

        await Assert.That(tenants).IsEquivalentTo(IdsOf(North.ToString()));
    }

    [Test]
    public async Task An_update_and_a_delete_do_not_reach_another_tenant()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(North);

        var renamed = await session.IsolatedRename(101, "taken");
        var returned = await session.IsolatedRenameReturning(101, "taken");
        var removed = await session.IsolatedRemove(101);

        await Assert.That(renamed).IsEqualTo(0);
        await Assert.That(returned).IsNull();
        await Assert.That(removed).IsEqualTo(0);
        await Assert.That(await PupilsAsync(school)).Contains("101 pupil 101 1010");
    }

    [Test]
    public async Task An_update_returns_and_counts_the_rows_of_the_tenant()
    {
        await using var school = await SeededAsync();

        await using (var session = await school.OpenAsync(North))
        {
            var renamed = await session.IsolatedRename(1, "first");
            var returned = await session.IsolatedRenameReturning(1, "again");

            await Assert.That(renamed).IsEqualTo(1);
            await Assert.That(returned).IsEqualTo("again");
        }

        await AssertSouthReadsItsOwnAsync(school);
    }

    [Test]
    public async Task A_row_cannot_be_given_to_another_tenant()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(North);
        await session.IsolatedAddPupil(2, "second", 0);

        await Assert
            .That(async () => await session.IsolatedGiveAway(2, South))
            .Throws<PostgresException>();
    }

    [Test]
    public async Task An_upsert_over_the_row_of_another_tenant_is_refused()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(North);

        var own = await session.IsolatedPut(1, "kept", 5);

        await Assert.That(own.Credits).IsEqualTo(15);

        await Assert
            .That(async () => await session.IsolatedPut(101, "taken", 5))
            .Throws<PostgresException>();

        await Assert.That(await PupilsAsync(school)).Contains("101 pupil 101 1010");
    }

    // The value is bound by the unit, and by the default of the column for an insert that Goodb does not write.
    [Test]
    public async Task A_tenant_that_is_kept_in_a_column_of_another_type_is_kept_apart()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        await using (var north = await school.OpenAsync(North))
        {
            await north.IsolatedAddLedger(1, "north");
        }

        await using var south = await school.OpenAsync(South);
        await south.IsolatedAddLedger(2, "south");

        await school.ExecuteAsOwnerAsync(
            $"BEGIN; SELECT set_config('isolation.tenant_id', '{South}', true); "
                + "INSERT INTO isolation.ledger (id, note) VALUES (3, 'by hand'); COMMIT;"
        );

        var ledgers = await ListAsync(south.IsolatedLedgers());

        await Assert.That(ledgers.Select(x => x.Id)).IsEquivalentTo(IdsOf(2, 3));
        await Assert.That(ledgers.Select(x => x.TenantId).Distinct().Single()).IsEqualTo(South);
    }

    [Test]
    public async Task A_query_without_from_gives_the_values_of_the_session()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        await school.ExecuteAsOwnerAsync(
            "CREATE OR REPLACE FUNCTION public.goodb_same(value uuid) RETURNS uuid "
                + "LANGUAGE sql IMMUTABLE AS 'SELECT value'"
        );

        await using var session = await school.OpenAsync(South);

        var who = await session.IsolatedWho();

        await Assert.That(who.Tenant).IsEqualTo(South);
    }

    [Test]
    public async Task A_join_along_a_path_sees_what_the_policies_let_through()
    {
        await using var school = await SeededAsync();

        await using (var high = await school.OpenAsync(North, clearance: 3))
        {
            await high.IsolatedAddClue(1, secret: 1, hint: 2, previous: null);
            await high.IsolatedAddClue(2, secret: 2, hint: 1, previous: null);
            await high.IsolatedAddClue(3, secret: 1, hint: null, previous: null);
        }

        await using (var low = await school.OpenAsync(North, clearance: 1))
        {
            await Assert
                .That(await low.IsolatedCluesJoined())
                .IsEquivalentTo([
                    new IsolatedCluesJoinedResult(1, "open", "open"),
                    new IsolatedCluesJoinedResult(3, "open", "open"),
                ]);

            await Assert
                .That(await low.IsolatedCluesLeft())
                .IsEquivalentTo([
                    new IsolatedCluesLeftResult(1, "open"),
                    new IsolatedCluesLeftResult(2, null),
                    new IsolatedCluesLeftResult(3, "open"),
                ]);

            await Assert
                .That(await low.IsolatedHintsLeft())
                .IsEquivalentTo([
                    new IsolatedHintsLeftResult(1, null, null),
                    new IsolatedHintsLeftResult(2, "open", "open"),
                    new IsolatedHintsLeftResult(3, null, null),
                ]);
        }

        await using var south = await school.OpenAsync(South, clearance: 3);

        await Assert.That(await south.IsolatedCluesLeft()).IsEmpty();

        await Assert
            .That(await south.IsolatedMarksOfPupils())
            .IsEquivalentTo([new IsolatedMarksOfPupilsResult(101, "pupil 101", "lesson 101")]);
    }

    [Test]
    public async Task What_a_policy_hides_behind_an_optional_path_takes_no_row_away()
    {
        await using var school = await SeededAsync();

        await using (var high = await school.OpenAsync(North, clearance: 3))
        {
            await high.IsolatedAddClue(1, secret: 2, hint: null, previous: null);
            await high.IsolatedAddClue(2, secret: 1, hint: null, previous: 1);
            await high.IsolatedAddClue(3, secret: 1, hint: null, previous: 2);
        }

        await using var low = await school.OpenAsync(North, clearance: 1);

        await Assert
            .That(await low.IsolatedCluesBefore())
            .IsEquivalentTo([
                new IsolatedCluesBeforeResult(2, null),
                new IsolatedCluesBeforeResult(3, "open"),
            ]);

        await Assert
            .That(
                (await low.IsolatedCluesBeforeShaped()).Select(x =>
                    (x.Id, x.Previous!.Id, x.Previous.Secret.Clues.Count)
                )
            )
            .IsEquivalentTo([(2, 1, 0), (3, 2, 2)]);

        await Assert
            .That(await low.IsolatedCluesOfTheSecretBefore())
            .IsEquivalentTo([
                new IsolatedCluesOfTheSecretBeforeResult(2, 0),
                new IsolatedCluesOfTheSecretBeforeResult(3, 2),
            ]);

        // The row that is joined is there, and so has to be its secret.
        await Assert
            .That(await low.IsolatedCluesBeforeByPathAndRow())
            .IsEquivalentTo([new IsolatedCluesBeforeByPathAndRowResult(3, "open", "open")]);

        await Assert
            .That(await low.IsolatedCluesBeforeByRowAndPath())
            .IsEquivalentTo([new IsolatedCluesBeforeByRowAndPathResult(3, "open", "open")]);
    }

    [Test]
    public async Task A_second_policy_narrows_the_first()
    {
        await using var school = await SeededAsync();

        await using (var low = await school.OpenAsync(North, clearance: 1))
        {
            var secrets = await ListAsync(low.IsolatedSecrets());

            await Assert.That(secrets.Select(x => x.Id)).IsEquivalentTo(IdsOf(1));
        }

        await using var high = await school.OpenAsync(North, clearance: 3);
        var all = await ListAsync(high.IsolatedSecrets());

        await Assert.That(all.Select(x => x.Id)).IsEquivalentTo(IdsOf(1, 2));
    }

    [Test]
    public async Task The_value_ends_with_each_call_on_the_one_connection()
    {
        await using var school = await SeededAsync();
        var (_, backend) = await school.LeftOnConnectionAsync();

        await using (var session = await school.OpenAsync(North))
        {
            await ListAsync(session.IsolatedPupils());
        }

        await Assert.That(await school.LeftOnConnectionAsync()).IsEqualTo(("", backend));
        await AssertSouthReadsItsOwnAsync(school);
    }

    [Test]
    public async Task The_value_holds_through_a_transaction_and_ends_with_it()
    {
        await using var school = await SeededAsync();
        var (_, backend) = await school.LeftOnConnectionAsync();

        foreach (var commit in new[] { true, false })
        {
            await using (var session = await school.OpenAsync(North))
            {
                await using var transaction = await session.BeginTransactionAsync();
                await session.IsolatedRename(1, "inside");
                var seen = await ListAsync(session.IsolatedPupils());

                await Assert.That(seen.Single().Name).IsEqualTo("inside");

                if (commit)
                {
                    await transaction.CommitAsync();
                }
                else
                {
                    await transaction.RollbackAsync();
                }
            }

            await Assert.That(await school.LeftOnConnectionAsync()).IsEqualTo(("", backend));
        }

        await AssertSouthReadsItsOwnAsync(school);
    }

    [Test]
    public async Task The_value_does_not_survive_a_failure()
    {
        await using var school = await SeededAsync();
        var (_, backend) = await school.LeftOnConnectionAsync();

        foreach (var inTransaction in new[] { false, true })
        {
            await using (var session = await school.OpenAsync(North))
            {
                await using var transaction = inTransaction
                    ? await session.BeginTransactionAsync()
                    : null;

                await Assert
                    .That(async () => await session.IsolatedAddPupil(1, "twice", 0))
                    .Throws<PostgresException>();
            }

            await Assert.That(await school.LeftOnConnectionAsync()).IsEqualTo(("", backend));
        }

        await AssertSouthReadsItsOwnAsync(school);
    }

    [Test]
    public async Task The_value_does_not_survive_a_cancellation()
    {
        await using var school = await SeededAsync();

        await using (var session = await school.OpenAsync(North))
        {
            using var cancellation = new CancellationTokenSource();
            await cancellation.CancelAsync();

            await Assert
                .That(async () => await session.IsolatedRename(1, "never", cancellation.Token))
                .Throws<OperationCanceledException>();
        }

        // A statement that the server is at, and is stopped: a lock of the owner holds it.
        await using var holder = new NpgsqlConnection(school.OwnerConnection);
        await holder.OpenAsync();
        await using var hold = await holder.BeginTransactionAsync();

        await using (
            var lockRow = new NpgsqlCommand(
                "SELECT 1 FROM isolation.pupil WHERE id = 1 FOR UPDATE",
                holder,
                hold
            )
        )
        {
            await lockRow.ExecuteNonQueryAsync();
        }

        await using (var session = await school.OpenAsync(North))
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));

            await Assert
                .That(async () => await session.IsolatedRename(1, "stopped", cancellation.Token))
                .Throws<OperationCanceledException>();
        }

        var (tenant, _) = await school.LeftOnConnectionAsync();

        await Assert.That(tenant).IsEqualTo("");
        await AssertSouthReadsItsOwnAsync(school);
    }

    [Test]
    public async Task The_value_does_not_survive_an_abandoned_read()
    {
        await using var school = await SeededAsync();
        var (_, backend) = await school.LeftOnConnectionAsync();

        await using (var session = await school.OpenAsync(North, clearance: 3))
        {
            await foreach (var _ in session.IsolatedSecrets())
            {
                break;
            }
        }

        await Assert.That(await school.LeftOnConnectionAsync()).IsEqualTo(("", backend));

        // Left in the middle of an enumeration, with the session disposed under it.
        var abandoned = await school.OpenAsync(North, clearance: 3);
        var rows = abandoned.IsolatedSecrets().GetAsyncEnumerator();
        await rows.MoveNextAsync();
        await abandoned.DisposeAsync();
        await rows.DisposeAsync();

        var (tenant, _) = await school.LeftOnConnectionAsync();

        await Assert.That(tenant).IsEqualTo("");
        await AssertSouthReadsItsOwnAsync(school);
    }

    [Test]
    public async Task A_session_without_values_is_refused_before_anything_is_sent()
    {
        await using var school = await SeededAsync();
        await using var session = await school.Sessions.OpenSessionAsync();

        await Assert.That(() => session.IsolatedPupils()).Throws<InvalidOperationException>();

        await Assert
            .That(async () => await session.GetAsync(new PupilKey(1)))
            .Throws<InvalidOperationException>();

        await Assert
            .That(async () => await session.IsolatedRename(1, "x"))
            .Throws<InvalidOperationException>();

        await Assert
            .That(async () => await session.IsolatedRemove(1))
            .Throws<InvalidOperationException>();

        await Assert
            .That(async () => await session.IsolatedPut(1, "x", 1))
            .Throws<InvalidOperationException>();
    }

    // As the record of another assembly would be, whose setting is named alike.
    private sealed record SouthernValues : ISessionValues
    {
        public IReadOnlyList<SessionSetting> Settings =>
            [SessionSetting.Of("Isolation.Tenant_Id", South)];
    }

    [Test]
    public async Task Two_records_that_give_one_setting_different_values_are_refused()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        await Assert
            .That(async () =>
                await school.Sessions.OpenSessionAsync([
                    IsolatedSchool.ValuesOf(North),
                    new SouthernValues(),
                ])
            )
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task A_setting_that_two_records_read_is_sent_once()
    {
        var received = new ReceivedStatements(GoodbSqlite.CreateDataSource("Data Source=:memory:"));

        await using var sessions = new SessionFactory(received);

        await using var session = await sessions.OpenSessionAsync([
            IsolatedSchool.ValuesOf(South),
            new SouthernValues(),
        ]);

        await Assert
            .That(received.Settings.Select(x => x.Name).Order(StringComparer.Ordinal))
            .IsEquivalentTo(["isolation.clearance", "isolation.tenant_id"]);
    }

    // As a record that was written by hand and left a place of its array unfilled.
    private sealed record UnfilledValues : ISessionValues
    {
        public IReadOnlyList<SessionSetting> Settings => new SessionSetting[1];
    }

    [Test]
    public async Task A_setting_that_was_never_made_is_refused()
    {
        await using var database = await ProviderHarness.CreateAsync("sqlite");

        await Assert
            .That(async () => await database.Factory.OpenSessionAsync(new UnfilledValues()))
            .Throws<ArgumentException>();
    }

    // The table is made by hand: a schema with '@policy' cannot be applied to SQLite, so this project declares none.
    [Test]
    public async Task A_policy_that_has_to_hold_everywhere_is_refused_on_SQLite_before_a_statement()
    {
        await using var database = await ProviderHarness.CreateAsync("sqlite");

        await using var session = await database.Factory.OpenSessionAsync(
            IsolatedSchool.ValuesOf(North)
        );

        var table = new PolicedTable(
            "isolation_pupil",
            "isolation.Pupil",
            "pupil_policy",
            HoldsEverywhere: true,
            typeof(IsolationSessionValues),
            "goodb: true"
        );

        await Assert.That(() => session.RequirePolicies([table])).Throws<NotSupportedException>();

        await Assert
            .That(() => session.RequirePolicies([table with { HoldsEverywhere = false }]))
            .ThrowsNothing();
    }

    [Test]
    public async Task A_role_that_no_policy_holds_is_refused()
    {
        await using var school = await SeededAsync();
        await using var sessions = GoodbPostgres.CreateSessionFactory(school.OwnerConnection);
        await using var session = await sessions.OpenSessionAsync(IsolatedSchool.ValuesOf(North));

        await Assert
            .That(async () => await session.IsolatedRemove(1))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("is not held by the policy");

        await Assert.That(await PupilsAsync(school)).Contains("1 pupil 1 10");
    }

    [Test]
    public async Task The_option_lets_a_role_that_bypasses_policies_run_and_see_every_row()
    {
        await using var school = await SeededAsync();

        await using var sessions = GoodbPostgres.CreateSessionFactory(
            school.OwnerConnection,
            new PostgreSqlOptions { DangerouslyAllowRoleThatBypassesPolicies = true }
        );

        await using var session = await sessions.OpenSessionAsync(IsolatedSchool.ValuesOf(North));
        var pupils = await ListAsync(session.IsolatedPupils());

        await Assert.That(pupils.Select(x => x.Id)).IsEquivalentTo(IdsOf(1, 101));
    }

    [Test]
    public async Task A_table_that_lost_its_policy_is_refused()
    {
        await using var school = await SeededAsync();
        await school.ExecuteAsOwnerAsync("DROP POLICY pupil_policy ON isolation.pupil");
        // A data source that has not asked yet: what one has found held, it does not ask again.
        await using var sessions = GoodbPostgres.CreateSessionFactory(school.ApplicationConnection);
        await using var session = await sessions.OpenSessionAsync(IsolatedSchool.ValuesOf(North));

        await Assert.That(() => session.IsolatedPupils()).ThrowsNothing();

        await Assert
            .That(async () => await ListAsync(session.IsolatedPupils()))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("does not have row level security");
    }

    // A table that existed is left as it is, so the policy of its name may be the one of an older schema.
    [Test]
    [Arguments("USING (true)")]
    [Arguments("USING (tenant_id IS NOT NULL)")]
    public async Task A_policy_of_the_same_name_with_another_condition_is_refused(string rule)
    {
        await using var school = await SeededAsync();

        await school.ExecuteAsOwnerAsync(
            $"DROP POLICY pupil_policy ON isolation.pupil; CREATE POLICY pupil_policy ON isolation.pupil {rule}"
        );

        await AssertPupilsRefusedAsync(school, "is not the one of this schema");
    }

    [Test]
    [Arguments("AS RESTRICTIVE")]
    [Arguments("FOR SELECT")]
    [Arguments("TO pg_monitor")]
    public async Task A_policy_that_does_not_govern_every_statement_of_the_role_is_refused(
        string narrowed
    )
    {
        await using var school = await SeededAsync();

        // The comment and the condition stay as Goodb wrote them.
        await school.ExecuteAsOwnerAsync(
            $"""
            DO $$
            DECLARE rule text; mark text;
            BEGIN
              SELECT pg_get_expr(polqual, polrelid), obj_description(oid, 'pg_policy') INTO rule, mark
                FROM pg_policy WHERE polrelid = 'isolation.pupil'::regclass AND polname = 'pupil_policy';
              DROP POLICY pupil_policy ON isolation.pupil;
              EXECUTE format('CREATE POLICY pupil_policy ON isolation.pupil {narrowed} USING (%s)', rule);
              EXECUTE format('COMMENT ON POLICY pupil_policy ON isolation.pupil IS %L', mark);
            END $$
            """
        );

        await AssertPupilsRefusedAsync(school, "is not the one of this schema");
    }

    private static async Task AssertPupilsRefusedAsync(IsolatedSchool school, string message)
    {
        await using var sessions = GoodbPostgres.CreateSessionFactory(school.ApplicationConnection);
        await using var session = await sessions.OpenSessionAsync(IsolatedSchool.ValuesOf(North));

        await Assert
            .That(async () => await ListAsync(session.IsolatedPupils()))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(message);
    }

    [Test]
    public async Task Another_permissive_policy_that_would_widen_is_refused()
    {
        await using var school = await SeededAsync();
        await school.ExecuteAsOwnerAsync("CREATE POLICY everyone ON isolation.pupil USING (true)");
        // A data source that has not asked yet: what one has found held, it does not ask again.
        await using var sessions = GoodbPostgres.CreateSessionFactory(school.ApplicationConnection);
        await using var session = await sessions.OpenSessionAsync(IsolatedSchool.ValuesOf(North));

        await Assert
            .That(async () => await ListAsync(session.IsolatedPupils()))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("everyone");
    }

    [Test]
    public async Task SQLite_runs_the_units_and_binds_the_values_without_the_isolation()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        foreach (var (tenant, id) in new[] { (North, 1), (South, 101) })
        {
            await using var writer = await harness.Factory.OpenSessionAsync(
                IsolatedSchool.ValuesOf(tenant)
            );

            await writer.IsolatedAddPupil(id, "pupil", 0);
        }

        await using var session = await harness.Factory.OpenSessionAsync(
            IsolatedSchool.ValuesOf(North)
        );

        var all = await ListAsync(session.IsolatedPupils());
        var own = await ListAsync(session.IsolatedPupilsOfSession());

        await Assert.That(all.Select(x => x.TenantId)).IsEquivalentTo(IdsOf(North, South));
        await Assert.That(own.Select(x => x.Id)).IsEquivalentTo(IdsOf(1));

        await using var without = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await without.IsolatedAddPupil(2, "x", 0))
            .Throws<InvalidOperationException>();
    }
}
