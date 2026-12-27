using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Stalls;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

// Feature 041, attacked: what one tenant might do, or what might be left behind, to reach another one.
public sealed class PolicyAttackConformanceTests
{
    private static readonly Guid North = IsolatedSchool.North;

    private static readonly Guid South = IsolatedSchool.South;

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

    private static async Task<List<int>> PupilIdsAsync(ISession session) =>
        [.. (await ListAsync(session.IsolatedPupils())).Select(x => x.Id)];

    private static async Task<string> SeenByAsync(ISession session) =>
        string.Join(',', await PupilIdsAsync(session));

    // A statement of the application's own, on the one connection of the pool, without any value.
    private static async Task<long> RawCountAsync(IsolatedSchool school)
    {
        await using var db = await school.Source.OpenAsync();

        var rows = db.QueryAsync(
            new AdmittedStatement(new PreparedStatement("SELECT count(*) FROM isolation.pupil")),
            static reader => reader.GetValue<long>(0)
        );

        await foreach (var row in rows)
        {
            return row;
        }

        throw new InvalidOperationException("The query returned no row.");
    }

    private static async Task RawAsync(IsolatedSchool school, string sql)
    {
        await using var db = await school.Source.OpenAsync();
        await db.ExecuteAsync(new AdmittedStatement(new PreparedStatement(sql)));
    }

    [Test]
    public async Task A_connection_that_had_values_gives_no_row_to_a_statement_without_them()
    {
        await using var school = await SeededAsync();

        await using (var session = await school.OpenAsync(North))
        {
            await Assert.That(await SeenByAsync(session)).IsEqualTo("1");
        }

        // The setting stays behind as an empty text, which no tenant is, and which no cast fails on.
        await Assert.That(await RawCountAsync(school)).IsEqualTo(0);

        await using var without = await school.Sessions.OpenSessionAsync();

        await Assert.That(() => without.IsolatedPupils()).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task A_setting_left_on_the_connection_for_its_whole_life_does_not_change_a_session()
    {
        await using var school = await SeededAsync();
        await RawAsync(school, $"SELECT set_config('isolation.tenant_id', '{South}', false)");

        // The application's own SQL trusts what is on the connection: the guide says so.
        await Assert.That(await RawCountAsync(school)).IsEqualTo(1);

        await using (var session = await school.OpenAsync(North))
        {
            await Assert.That(await SeenByAsync(session)).IsEqualTo("1");

            await using var transaction = await session.BeginTransactionAsync();
            await session.IsolatedAddPupil(2, "second", 0);

            await Assert.That(await SeenByAsync(session)).IsEqualTo("1,2");

            await transaction.CommitAsync();
        }

        await using var without = await school.Sessions.OpenSessionAsync();

        await Assert.That(() => without.IsolatedPupils()).Throws<InvalidOperationException>();

        var tenants = await school.RowsAsOwnerAsync(
            "SELECT tenant_id::text FROM isolation.pupil WHERE id = 2"
        );

        await Assert.That(tenants.Single()).IsEqualTo(North.ToString());
    }

    [Test]
    public async Task An_exception_of_the_application_inside_a_transaction_leaves_nothing_behind()
    {
        await using var school = await SeededAsync();
        var (_, backend) = await school.LeftOnConnectionAsync();

        async Task FailAsync()
        {
            await using var session = await school.OpenAsync(North);
            await using var transaction = await session.BeginTransactionAsync();
            await session.IsolatedRename(1, "lost");

            throw new TimeoutException("of the application");
        }

        await Assert.That(FailAsync).Throws<TimeoutException>();
        await Assert.That(await school.LeftOnConnectionAsync()).IsEqualTo(("", backend));
        await Assert.That(await RawCountAsync(school)).IsEqualTo(0);

        // A session that is disposed with its transaction open, which was never disposed itself.
        var careless = await school.OpenAsync(North);
        await careless.BeginTransactionAsync();
        await careless.IsolatedRename(1, "lost");
        await careless.DisposeAsync();

        await using var next = await school.OpenAsync(South);

        await Assert.That(await SeenByAsync(next)).IsEqualTo("101");
        var names = await school.RowsAsOwnerAsync("SELECT name FROM isolation.pupil WHERE id = 1");

        await Assert.That(names.Single()).IsEqualTo("pupil 1");
    }

    [Test]
    public async Task A_cancellation_inside_a_transaction_leaves_nothing_behind()
    {
        await using var school = await SeededAsync();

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
            await using var transaction = await session.BeginTransactionAsync();
            await session.IsolatedAddPupil(2, "second", 0);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));

            await Assert
                .That(async () => await session.IsolatedRename(1, "stopped", cancellation.Token))
                .Throws<OperationCanceledException>();

            // The same session, after its transaction was stopped: it may be refused, and no more.
            var after = string.Empty;

            try
            {
                after = await SeenByAsync(session);
            }
            catch (Exception exception)
                when (exception is InvalidOperationException or NpgsqlException)
            {
                after = "refused";
            }

            await Assert.That(after).IsNotEqualTo("101");
            await Assert.That(after).DoesNotContain("101");
        }

        await using var next = await school.OpenAsync(South);

        await Assert.That(await SeenByAsync(next)).IsEqualTo("101");
    }

    [Test]
    public async Task Sessions_of_two_tenants_at_once_do_not_see_each_other()
    {
        await using var school = await SeededAsync();
        var connection = new NpgsqlConnectionStringBuilder(school.ApplicationConnection)
        {
            MaxPoolSize = 4,
            Timeout = 60,
        }.ConnectionString;
        await using var sessions = GoodbPostgres.CreateSessionFactory(connection);

        var seen = await Task.WhenAll(
            Enumerable
                .Range(0, 200)
                .Select(async i =>
                {
                    var tenant = i % 2 == 0 ? North : South;
                    await using var session = await sessions.OpenSessionAsync(
                        IsolatedSchool.ValuesOf(tenant)
                    );
                    await using var transaction =
                        i % 3 == 0 ? await session.BeginTransactionAsync() : null;

                    await Task.Yield();

                    return (i % 2, await SeenByAsync(session));
                })
        );

        await Assert.That(seen.Distinct().Order()).IsEquivalentTo(new[] { (0, "1"), (1, "101") });
    }

    private static readonly string[] HostileBranches =
    [
        "o'brien",
        "x'; SELECT set_config('stalls.branch','south',false); --",
        "x', true), set_config('stalls.branch','south",
        "\"south\"",
        "south\\",
        "$1",
        "%",
        " south",
        "SOUTH",
        "süd\n☃",
        new string('a', 200_000),
    ];

    private static ValueTask<ISession> OpenBranchAsync(IsolatedSchool school, string branch) =>
        school.Sessions.OpenSessionAsync(new StallsSessionValues { Branch = branch });

    private static async Task<string> StallsOfAsync(IsolatedSchool school, string branch)
    {
        await using var session = await OpenBranchAsync(school, branch);

        return string.Join(',', (await ListAsync(session.StallList())).Select(x => x.Id));
    }

    [Test]
    public async Task A_hostile_session_value_is_a_value_and_nothing_more()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        await using (var session = await OpenBranchAsync(school, "south"))
        {
            await session.AddStall(1, "southern");
        }

        for (var i = 0; i < HostileBranches.Length; i++)
        {
            var branch = HostileBranches[i];

            await using (var session = await OpenBranchAsync(school, branch))
            {
                await session.AddStall(i + 2, "own");
            }

            await Assert.That(await StallsOfAsync(school, branch)).IsEqualTo($"{i + 2}");
            await Assert.That(await StallsOfAsync(school, "south")).IsEqualTo("1");
        }
    }

    // PostgreSQL keeps an empty setting and an unset one alike, so goodb takes none.
    [Test]
    public async Task An_empty_session_value_is_refused()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        await Assert
            .That(async () =>
            {
                await using var session = await OpenBranchAsync(school, string.Empty);

                await ListAsync(session.StallList());
            })
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task A_session_value_that_PostgreSQL_cannot_hold_fails_the_statement()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        await school.ExecuteAsOwnerAsync(
            "INSERT INTO stalls.stall (id, branch, name) VALUES (1, 'south', 's')"
        );

        await using var session = await OpenBranchAsync(school, "south\0north");

        await Assert
            .That(async () => await ListAsync(session.StallList()))
            .Throws<PostgresException>();
    }

    // What cannot be helped: a unique key is checked over all rows, so that a conflict tells that a value exists.
    [Test]
    public async Task A_key_of_another_tenant_is_told_apart_from_a_free_one_and_nothing_else()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(North);

        var taken = await Assert
            .That(async () => await session.IsolatedAddPupil(101, "probe", 0))
            .Throws<PostgresException>();

        await Assert.That(taken!.SqlState).IsEqualTo(PostgresErrorCodes.UniqueViolation);

        await Assert.That(taken.ToString()).DoesNotContain("pupil 101");
        await Assert.That(taken.ToString()).DoesNotContain(South.ToString());
    }

    // The reference shares the tenant: a lesson of another tenant is as absent as one that nobody has.
    [Test]
    public async Task A_reference_that_shares_the_tenant_does_not_tell_that_another_tenant_has_a_row()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(North);
        var states = new List<string>();

        foreach (var lesson in new[] { 101, 999 })
        {
            var refused = await Assert
                .That(async () => await session.IsolatedAddMark(2, 1, lesson, 1))
                .Throws<PostgresException>();

            states.Add(refused!.SqlState);
        }

        await Assert.That(states.Distinct().Single()).IsEqualTo("23503");
    }

    // One statement writes the whole list (055), so one row that the policy refuses leaves none of them.
    [Test]
    public async Task A_row_of_a_list_that_the_policy_refuses_leaves_no_row()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        // The pool has one connection, so the session is closed before another reads.
        await using (var session = await OpenBranchAsync(school, "south"))
        {
            await session.AddStalls([
                new NewStall(1, "one", "north"),
                new NewStall(2, "two", "north"),
            ]);

            await Assert
                .That(async () =>
                    await session.AddStallsOf([
                        new NewStall(3, "three", "south"),
                        new NewStall(4, "four", "north"),
                    ])
                )
                .Throws<PostgresException>();
        }

        await Assert.That(await StallsOfAsync(school, "south")).IsEqualTo("1,2");
        await Assert.That(await StallsOfAsync(school, "north")).IsEqualTo("");
    }
}
