using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Vacancy;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A missing value (052) together with columns of another type (044), policies (041), the shared parts of a composite
/// reference (040), the items and shapes of 047, and the log of the SQL (050).
/// </summary>
public sealed class MissingValueIntegrationConformanceTests
{
    // The values that the statements take away are those of the defaults: a data statement writes no literal to a
    // column of another type yet.
    private const string Typed = """
        module app;

        create module app;
        create entity Target { id: Int @primary; }
        create entity Task {
          id: Int @primary;
          email: String? @postgres::column_type("public.citext") @default("a@b");
          legacy: Uuid? @postgres::column_type("text") @default("0f000000-0000-4000-8000-000000000002");
          target: Target?;
        }
        """;

    private const string Emptied = """
        module app;

        insert Target g { g.id = 1 }
        insert Task t { t.id = 1 t.target = 1 }
        insert Task t { t.id = 2 t.email = null t.legacy = null t.target = null }
        update Task t where t.id == 1 set { t.email = null t.legacy = null t.target = null }
        """;

    private static readonly Guid Account = new("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static readonly Guid Tenant = new("7c9e6679-7425-40de-944b-e07fc1f90ae7");

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_column_of_another_type_takes_and_gives_up_its_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync(
            Values(IsolatedSchool.North)
        );
        await session.AddAccount(Account);
        await session.AddMembership(Tenant, Account);

        await AssertEmpty(await AddEmpty(session, 1));
        await AssertFull((await SetPresent(session, 1))!);
        await AssertEmpty((await SetEmpty(session, 1))!);
        await SetPresent(session, 1);
        await AssertEmpty((await session.ClearTyped(1))!);
        await AssertEmpty((await session.Typed().ToListAsync()).Single());
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_stands_for_a_missing_value_is_cast_to_the_type_of_the_column(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync(
            Values(IsolatedSchool.North)
        );
        await session.AddAccount(Account);
        await session.AddMembership(Tenant, Account);
        await AddEmpty(session, 1);
        await SetPresent(session, 1);

        await session.FillTyped(1, null, null);
        var kept = (await session.Typed().ToListAsync()).Single();

        await Assert.That(kept.Email).IsEqualTo("Ada@example.org");
        await Assert.That(kept.Legacy).IsEqualTo(Account);
    }

    // The database refuses the row that the policy would not give back: a member compared by it holds no nothing.
    [Test]
    public async Task A_policy_refuses_the_missing_value_of_a_member_that_it_compares()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await using var session = await school.Sessions.OpenSessionAsync(
            Values(IsolatedSchool.North)
        );
        await session.AddOwnedByDefault(1);

        await AssertRefused(async () => await session.Disown(1));
        await AssertRefused(async () => await session.SetOwner(1, null));
        await AssertRefused(async () => await session.AddOwned(2, null));
        await AssertRefused(async () => await session.AddDisowned(3));

        var rows = await session.Owned().ToListAsync();
        await Assert
            .That(rows.Select(x => (x.Id, x.Owner, x.Note)))
            .IsEquivalentTo([(1, (int?)1, (string?)null)]);
    }

    [Test]
    public async Task A_policy_that_takes_a_missing_value_lets_it_be_written()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await WriteMissingReviews(school);

        await using var other = await school.Sessions.OpenSessionAsync(
            Values(IsolatedSchool.North, member: 2)
        );
        var reviewed = await other.Reviewed().ToListAsync();
        var kept = await other.Kept().ToListAsync();

        await Assert
            .That(reviewed.Select(x => x.Reviewer))
            .IsEquivalentTo(new int?[] { null, null });
        await Assert.That(kept.Select(x => x.KeeperId)).IsEquivalentTo(new int?[] { null, null });
    }

    [Test]
    public async Task A_missing_reference_beside_a_shared_member_leaves_the_member_to_the_policy()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await using var session = await school.Sessions.OpenSessionAsync(
            Values(IsolatedSchool.North)
        );
        await session.AddStudent(1);

        await AssertWithdrawn(session);
        await AssertMissingCohortIsNotCompared(session);

        await AssertRefused(async () => await session.AddEnrolment(2, IsolatedSchool.South, null));
    }

    // SQLite keeps no tenant apart, and writes what PostgreSQL would take from the same session.
    [Test]
    public async Task A_missing_reference_beside_a_shared_member_is_written_on_sqlite()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync(
            Values(IsolatedSchool.North)
        );
        await session.AddStudent(1);

        await AssertWithdrawn(session);
        await AssertMissingCohortIsNotCompared(session);

        await session.AddOwnedByDefault(1);
        await session.Disown(1);
        await Assert.That((await session.Owned().ToListAsync()).Single().Owner).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_that_is_not_there_and_a_value_that_is_missing_give_none(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync(
            Values(IsolatedSchool.North)
        );
        await session.AddKeeper(1);
        await session.AddBox(1, 1);
        await session.AddBox(2, null);
        await session.SetWord(1, "en", "hello");
        await session.AddLabel(1, 1, "en", "Title");

        await Assert.That(await TextAfterCopy(session, "en", null)).IsEqualTo("hello");
        await Assert.That(await TextAfterCopy(session, "fr", "x")).IsEqualTo("x");
        await Assert.That(await TextAfterCopy(session, "fr", null)).IsNull();

        var rows = await session.Boxes("en", null).ToListAsync();
        await Assert.That(rows[0].Word).IsEqualTo("hello");
        await Assert.That(rows[0].Title!.Text).IsEqualTo("Title");
        await Assert.That(rows[0].Named).IsEqualTo("Title");
        await Assert.That(rows[0].Chosen!.Id).IsEqualTo(1);
        await Assert.That(rows[1].Text).IsNull();
        await Assert.That(rows[1].Title).IsNull();
        await Assert.That(rows[1].Chosen).IsNull();
        await Assert.That(rows[1].Other).IsNull();
        await Assert
            .That((await session.Untitled("en").ToListAsync()).Select(x => x.Id))
            .IsEquivalentTo([2]);

        await session.EmptyBox(1);
        await Assert.That((await session.Boxes("en", "en").ToListAsync())[0].Chosen).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_value_is_logged_and_written_the_same(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var log = new RecordedLog();
        var factory =
            provider == "postgres"
                ? Goodb.Provider.PostgreSql.GoodbPostgres.CreateSessionFactory(
                    harness.ConnectionString,
                    log.ForPostgreSql(values: true)
                )
                : Goodb.Provider.Sqlite.GoodbSqlite.CreateSessionFactory(
                    harness.ConnectionString,
                    log.ForSqlite(values: true)
                );
        await using var session = await factory.OpenSessionAsync(Values(IsolatedSchool.North));
        await session.AddAccount(Account);
        await session.AddMembership(Tenant, Account);
        log.Clear();

        await AssertEmpty(await AddEmpty(session, 1));

        var entry = log.Entries.Single();
        await Assert.That(entry.Parameters).Contains("=null");
        await Assert.That(entry.Parameters).Contains("1");
    }

    [Test]
    public async Task A_data_statement_of_a_migration_writes_null_to_a_column_of_another_type()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var report = await new MigrationApplier(
            postgres.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(LanguageMigrations.Directory(Typed, Emptied));

        await sqlite.AppliesAsync(Typed, Emptied);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert
            .That(
                await postgres.RowsAsync(
                    "SELECT email IS NULL, legacy IS NULL, target_id IS NULL FROM app.task"
                )
            )
            .IsEquivalentTo(["True|True|True", "True|True|True"]);
        await Assert
            .That(
                await sqlite.RowsAsync(
                    "SELECT email IS NULL, legacy IS NULL, target_id IS NULL FROM \"app.task\""
                )
            )
            .IsEquivalentTo(["1|1|1", "1|1|1"]);
    }

    // Rows of member 1, which member 2 does not see until what the policy compares is taken away.
    private static async Task WriteMissingReviews(IsolatedSchool school)
    {
        await using var session = await school.Sessions.OpenSessionAsync(
            Values(IsolatedSchool.North)
        );
        await session.AddKeeper(1);
        await session.AddReviewed(1, 1);
        await session.AddKept(1, 1);

        await Assert.That(await session.Unreview(1)).IsEqualTo(1);
        await session.AddReviewed(2, null);
        await Assert.That(await session.HandOver(1, null)).IsEqualTo(1);
        await session.AddKept(2, null);
    }

    private static VacancySessionValues Values(Guid tenant, int member = 1) =>
        new() { Member = member, Tenant = tenant };

    private static ValueTask<Schema.Vacancy.Typed> AddEmpty(ISession session, int id) =>
        session.AddTyped(id, null, null, null, null, null, null, null, null);

    private static ValueTask<Schema.Vacancy.Typed?> SetEmpty(ISession session, int id) =>
        session.SetTyped(id, null, null, null, null, null, null, null, null);

    private static ValueTask<Schema.Vacancy.Typed?> SetPresent(ISession session, int id) =>
        session.SetTyped(
            id,
            "Ada@example.org",
            "10.0.0.1",
            "calm",
            Account,
            Account,
            "ada",
            Account,
            new MembershipKey(Tenant, Account)
        );

    private static async Task AssertFull(Schema.Vacancy.Typed row)
    {
        await Assert.That(row.Email).IsEqualTo("Ada@example.org");
        await Assert.That(row.Feeling).IsEqualTo("calm");
        await Assert.That(row.Legacy).IsEqualTo(Account);
        await Assert.That(row.External).IsEqualTo(Account);
        await Assert.That(row.Nickname).IsEqualTo("ada");
        await Assert.That(row.AccountId).IsEqualTo(Account);
        await Assert.That(row.MembershipTenant).IsEqualTo(Tenant);
        await Assert.That(row.MembershipAccountId).IsEqualTo(Account);
    }

    private static async Task AssertEmpty(Schema.Vacancy.Typed row)
    {
        object?[] held =
        [
            row.Email,
            row.Address,
            row.Feeling,
            row.Legacy,
            row.External,
            row.Nickname,
            row.AccountId,
            row.MembershipTenant,
            row.MembershipAccountId,
        ];

        await Assert.That(held.Count(x => x is not null)).IsEqualTo(0);
    }

    private static async Task AssertWithdrawn(ISession session)
    {
        await session.AddEnrolment(1, IsolatedSchool.North, 1);
        await Assert.That(await session.Withdraw(1)).IsEqualTo(1);
        var withdrawn = (await session.Enrolments().ToListAsync()).Single();

        await Assert.That(withdrawn.TenantId).IsEqualTo(IsolatedSchool.North);
        await Assert.That(withdrawn.Student).IsNull();
        await Assert.That(await session.Enrol(1, 1)).IsEqualTo(1);
        await Assert.That(await session.Enrol(1, null)).IsEqualTo(1);
        await Assert.That((await session.Enrolments().ToListAsync()).Single().Student).IsNull();
    }

    // The tenant of the row is that of the session, which a key that is missing is not compared with.
    private static async Task AssertMissingCohortIsNotCompared(ISession session)
    {
        await session.AddCohort(IsolatedSchool.North, 1);
        await session.AddInCohort(2, null);
        await session.AddInCohort(3, new CohortKey(IsolatedSchool.North, 1));

        await Assert
            .That(async () => await session.AddInCohort(4, new CohortKey(IsolatedSchool.South, 1)))
            .Throws<SharedPartMismatchException>();
    }

    private static async Task<string?> TextAfterCopy(ISession session, string key, string? fallback)
    {
        await session.CopyWord(1, key, fallback);

        return (await session.Boxes("en", null).ToListAsync())[0].Text;
    }

    private static async Task AssertRefused(Func<Task> write)
    {
        var refused = await Assert.That(write).Throws<PostgresException>();

        await Assert.That(refused!.SqlState).IsEqualTo(PostgresErrorCodes.InsufficientPrivilege);
    }
}
