using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Microsoft.Data.Sqlite;
using Npgsql;
using static Goodb.Providers.ConformanceTests.TenantApplication;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Session values over a connection of the application (067): what the application set is compared before each statement
/// that depends on it, and nothing is written.
/// </summary>
public sealed class ConnectionValuesConformanceTests
{
    private static readonly Guid North = IsolatedSchool.North;

    private static readonly Guid South = IsolatedSchool.South;

    private const string Missing = "is missing";

    private const string Different = "is different";

    [Test]
    public async Task The_values_that_the_application_set_give_the_rows_of_its_tenant()
    {
        await using var school = await SeededAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection,
            North
        );

        await using (var session = application.Session(North))
        {
            await session.IsolatedAddPupil(2, "second", 0);
            var pupils = await ListAsync(session.IsolatedPupils());
            var other = await session.GetAsync(new PupilKey(101));
            var renamed = await session.IsolatedRename(101, "taken");

            await Assert.That(pupils.Select(x => x.Id)).IsEquivalentTo(IdsOf(1, 2));
            await Assert.That(other).IsNull();
            await Assert.That(renamed).IsEqualTo(0);

            await Assert
                .That(session.SessionValues<IsolationSessionValues>())
                .IsEqualTo(IsolatedSchool.ValuesOf(North));
        }

        await Assert.That(await application.SettingAsync(Tenant)).IsEqualTo(North.ToString());
        await Assert.That(await application.SettingAsync(Clearance)).IsEqualTo("1");

        await application.Transaction.CommitAsync();

        await Assert.That(await PupilsAsync(school)).Contains("2 second");
    }

    [Test]
    [Arguments(null, Missing)]
    [Arguments("", Missing)]
    [Arguments("22222222-2222-2222-2222-222222222222", Different)]
    [Arguments("  ", Different)]
    public async Task A_value_that_is_not_the_one_given_refuses_every_statement_before_it_is_sent(
        string? set,
        string how
    )
    {
        await using var school = await SeededAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection
        );

        await application.SetAsync(Clearance, "1");

        if (set is not null)
        {
            await application.SetAsync(Tenant, set);
        }

        await using var session = application.Session(North);

        var refusals = new[]
        {
            await RefusalOf(async () => await session.IsolatedPupils().ToListAsync()),
            await RefusalOf(async () => await session.GetAsync(new PupilKey(1))),
            await RefusalOf(async () => await session.IsolatedAddPupil(2, "planted", 0)),
            await RefusalOf(async () => await session.IsolatedRename(1, "taken")),
            await RefusalOf(async () => await session.IsolatedRenameReturning(1, "taken")),
            await RefusalOf(async () => await session.IsolatedRemove(1)),
        };

        foreach (var refusal in refusals)
        {
            await AssertRefusedAsync(refusal, Tenant, how);
        }

        await Assert.That(await application.SettingAsync(Tenant)).IsEqualTo(set);

        // The transaction of the application goes on, and the session with it.
        await application.SetAsync(Tenant, North.ToString());
        await session.IsolatedAddPupil(3, "after", 0);
        await application.Transaction.CommitAsync();

        await Assert
            .That(await PupilsAsync(school))
            .IsEquivalentTo(["1 pupil 1", "3 after", "101 pupil 101"]);
    }

    [Test]
    public async Task Each_value_is_compared_and_one_that_differs_refuses()
    {
        await using var school = await SeededAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection,
            North,
            clearance: 1
        );

        await using var session = application.Session(North, clearance: 3);

        var refusal = await RefusalOf(async () => await session.IsolatedSecrets().ToListAsync());

        await AssertRefusedAsync(refusal, Clearance, Different);
        await Assert.That(refusal).DoesNotContain(Tenant);
    }

    [Test]
    public async Task A_setting_changed_between_two_statements_is_seen()
    {
        await using var school = await SeededAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection,
            North
        );

        await using var session = application.Session(North);
        await session.GetAsync(new PupilKey(1));
        await application.SetAsync(Tenant, South.ToString());

        var refusal = await RefusalOf(async () => await session.GetAsync(new PupilKey(1)));

        await AssertRefusedAsync(refusal, Tenant, Different);
        await Assert.That(await application.SettingAsync(Tenant)).IsEqualTo(South.ToString());
    }

    [Test]
    public async Task A_rollback_to_a_savepoint_that_restores_the_former_value_is_seen()
    {
        await using var school = await SeededAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection,
            South
        );

        await using var session = application.Session(North);
        await application.ExecuteAsync("SAVEPOINT mine");
        await application.SetAsync(Tenant, North.ToString());

        var inside = await session.GetAsync(new PupilKey(1));
        await application.ExecuteAsync("ROLLBACK TO SAVEPOINT mine");
        var refusal = await RefusalOf(async () => await session.GetAsync(new PupilKey(1)));

        await Assert.That(inside).IsNotNull();
        await AssertRefusedAsync(refusal, Tenant, Different);
    }

    [Test]
    public async Task A_value_set_for_the_session_counts_as_what_the_policy_reads()
    {
        await using var school = await SeededAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection
        );

        await application.SetAsync(Tenant, North.ToString(), isLocal: false);
        await application.SetAsync(Clearance, "1", isLocal: false);

        await using (var north = application.Session(North))
        {
            var pupils = await ListAsync(north.IsolatedPupils());

            await Assert.That(pupils.Select(x => x.Id)).IsEquivalentTo(IdsOf(1));
        }

        await using var south = application.Session(South);
        var refusal = await RefusalOf(async () => await south.IsolatedPupils().ToListAsync());

        await AssertRefusedAsync(refusal, Tenant, Different);
        await Assert.That(await application.SettingAsync(Tenant)).IsEqualTo(North.ToString());
    }

    [Test]
    public async Task A_uuid_in_upper_case_is_another_text()
    {
        var tenant = new Guid("abcdefab-cdef-abcd-efab-cdefabcdefab");
        await using var school = await IsolatedSchool.CreateAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection,
            tenant
        );

        await application.SetAsync(Tenant, tenant.ToString().ToUpperInvariant());
        await using var session = application.Session(tenant);

        var refusal = await RefusalOf(async () => await session.IsolatedPupils().ToListAsync());

        await Assert.That(refusal).Contains($"'{Tenant}' {Different}");
        await Assert.That(refusal).DoesNotContain(tenant.ToString());
    }

    [Test]
    public async Task A_unit_with_a_savepoint_is_refused_whole_and_the_transaction_goes_on()
    {
        await using var school = await SeededAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection,
            South
        );

        await using var session = application.Session(North);

        var refusal = await RefusalOf(async () =>
            await session.TenantKeyAddOperationWithStep(1, 1, "first")
        );

        await AssertRefusedAsync(refusal, Tenant, Different);
        await application.SetAsync(Tenant, North.ToString());
        await session.TenantKeyAddOperationWithStep(2, 2, "second");
        await Assert.That(await application.SettingAsync(Tenant)).IsEqualTo(North.ToString());
        await application.Transaction.CommitAsync();

        await Assert
            .That(await school.RowsAsOwnerAsync("SELECT id FROM isolation.operation"))
            .IsEquivalentTo(["2"]);
    }

    [Test]
    public async Task A_call_that_the_database_fails_leaves_the_settings_as_they_were()
    {
        await using var school = await SeededAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection,
            North
        );

        await using var session = application.Session(North);

        await using (await session.JoinOrBeginTransactionAsync())
        {
            await Assert
                .That(async () => await session.IsolatedAddPupil(1, "twice", 0))
                .Throws<PostgresException>();
        }

        await Assert.That(await application.SettingAsync(Tenant)).IsEqualTo(North.ToString());
        await Assert.That(await application.SettingAsync(Clearance)).IsEqualTo("1");
    }

    [Test]
    public async Task A_stream_is_compared_when_it_starts()
    {
        await using var school = await SeededAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection,
            North
        );

        await using var session = application.Session(North);
        var pupils = session.IsolatedPupils();

        await foreach (var pupil in pupils)
        {
            await Assert.That(pupil.Id).IsEqualTo(1);
        }

        await application.SetAsync(Tenant, South.ToString());

        // The same stream, read again, is another statement.
        var refusal = await RefusalOf(async () => await pupils.ToListAsync());

        await AssertRefusedAsync(refusal, Tenant, Different);
        await application.SetAsync(Tenant, North.ToString());
        await Assert.That((await ListAsync(pupils)).Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_unit_that_reads_a_value_without_a_policed_table_is_compared()
    {
        await using var school = await SeededAsync();

        await school.ExecuteAsOwnerAsync(
            "CREATE OR REPLACE FUNCTION public.goodb_same(value uuid) RETURNS uuid "
                + "LANGUAGE sql AS 'SELECT value'"
        );

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection
        );

        await using var session = application.Session(North);

        var refusal = await RefusalOf(async () => await session.IsolatedWho());

        await AssertRefusedAsync(refusal, Tenant, Missing);
    }

    [Test]
    public async Task A_role_that_no_policy_holds_is_refused_as_on_any_session()
    {
        await using var school = await SeededAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.OwnerConnection,
            North
        );

        await using (var session = application.Session(North))
        {
            var refusal = await RefusalOf(async () => await session.IsolatedPupils().ToListAsync());

            await Assert.That(refusal).Contains("is not held by the policy");
        }

        var allowing = new PostgreSqlOptions { DangerouslyAllowRoleThatBypassesPolicies = true };
        await using var unheld = application.Session(North, options: allowing);
        var pupils = await ListAsync(unheld.IsolatedPupils());

        await Assert.That(pupils.Select(x => x.Id)).IsEquivalentTo(IdsOf(1, 101));
    }

    [Test]
    public async Task The_log_holds_no_value_and_not_the_comparison()
    {
        await using var school = await SeededAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection,
            South
        );

        var log = new RecordedLog();
        await using var session = application.Session(North, options: log.ForPostgreSql());

        await RefusalOf(async () => await session.IsolatedRename(1, "taken"));
        await application.SetAsync(Tenant, North.ToString());
        await session.IsolatedRename(1, "kept");

        var written = log.Entries.Select(x =>
            string.Join(' ', x.Message, x.Exception?.ToString(), string.Join(' ', x.Properties))
        );

        var all = string.Join('\n', written);

        await Assert.That(log.Entries.Count).IsEqualTo(2);
        await Assert.That(all).DoesNotContain("current_setting");
        await Assert.That(all).DoesNotContain(North.ToString());
        await Assert.That(all).DoesNotContain(South.ToString());
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Values_without_a_transaction_are_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.OpenAsync(harness, provider);
        var values = IsolatedSchool.ValuesOf(North);

        var refusal = await Assert
            .That(() => SessionOf(caller, values))
            .Throws<ArgumentException>();

        await Assert.That(refusal!.ParamName).IsEqualTo("transaction");
        await Assert.That(refusal.Message).Contains("transaction");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task No_values_is_a_session_without_them(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.OpenAsync(harness, provider);

        await using var session = SessionOf(caller);

        var refusal = await RefusalOf(async () => await session.IsolatedPupils().ToListAsync());

        await Assert.That(refusal).Contains("holds no IsolationSessionValues");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_records_of_one_module_are_refused_as_by_a_factory(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.OpenAsync(harness, provider);
        await caller.BeginAsync();

        await Assert
            .That(() =>
                SessionOf(caller, IsolatedSchool.ValuesOf(North), IsolatedSchool.ValuesOf(South))
            )
            .Throws<ArgumentException>();
    }

    // What an application wrote before the values: the third argument is still the options.
    [Test]
    public async Task A_target_typed_third_argument_still_means_the_options()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync();

        await using var session = GoodbSqlite.CreateSession(connection, transaction, new());

        await Assert.That(session).IsNotNull();
    }

    [Test]
    public async Task On_sqlite_a_unit_binds_the_value_as_on_a_session_of_a_factory()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var caller = await Caller.OpenAsync(harness, "sqlite");
        ((SqliteConnection)caller.Connection).CreateFunction("goodb_same", (string x) => x);
        await caller.BeginAsync();

        await using (var south = SessionOf(caller, IsolatedSchool.ValuesOf(South)))
        {
            await south.IsolatedAddPupil(101, "theirs", 0);
        }

        await using var session = SessionOf(caller, IsolatedSchool.ValuesOf(North));
        await session.IsolatedAddPupil(1, "ours", 0);

        var own = await ListAsync(session.IsolatedPupilsOfSession());
        var all = await ListAsync(session.IsolatedPupils());
        var who = await session.IsolatedWho();

        await Assert.That(own.Select(x => x.Id)).IsEquivalentTo(IdsOf(1));
        await Assert.That(own.Single().TenantId).IsEqualTo(North);
        await Assert.That(all.Select(x => x.Id)).IsEquivalentTo(IdsOf(1, 101));
        await Assert.That(who.Tenant).IsEqualTo(North);
    }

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

    private static async Task AssertRefusedAsync(string refusal, string setting, string how)
    {
        await Assert.That(refusal).Contains($"'{setting}' {how}");
        await Assert.That(refusal).DoesNotContain(North.ToString());
        await Assert.That(refusal).DoesNotContain(South.ToString());
    }

    private static Task<IReadOnlyList<string>> PupilsAsync(IsolatedSchool school) =>
        school.RowsAsOwnerAsync("SELECT id, name FROM isolation.pupil ORDER BY id");

    private static ISession SessionOf(Caller caller, params IsolationSessionValues[] values) =>
        caller.Connection is NpgsqlConnection postgres
            ? GoodbPostgres.CreateSession(postgres, (NpgsqlTransaction?)caller.Transaction, values)
            : GoodbSqlite.CreateSession(
                (SqliteConnection)caller.Connection,
                (SqliteTransaction?)caller.Transaction,
                values
            );
}
