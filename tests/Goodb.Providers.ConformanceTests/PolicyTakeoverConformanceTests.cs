using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

// Feature 041 with the commands that record a migration without running it, and with migrations that came in another
// order: the policy that the files say may not be the one of the database.
public sealed class PolicyTakeoverConformanceTests
{
    private const string Session = "create module app; create session tenant_id: Uuid; ";

    private const string Members = "entity Note { tenant_id: Uuid; id: Int @primary }";

    private const string Policed =
        Session
        + "create entity Note { tenant_id: Uuid; id: Int @primary; rules { postgres::policy(tenant_id == session.tenant_id) } }";

    private const string PolicedEverywhere =
        Session
        + "create entity Note { tenant_id: Uuid; id: Int @primary; rules { policy(tenant_id == session.tenant_id) } }";

    private const string AddText = "module app; alter entity Note { add text: String? }";

    private const string FirstSetting =
        "module app; alter session tenant_id: Uuid @setting(\"app.first\")";

    private const string SecondSetting =
        "module app; alter session tenant_id: Uuid @setting(\"app.second\")";

    private const string TableByHand =
        "CREATE SCHEMA app; CREATE TABLE app.note (tenant_id uuid NOT NULL, "
        + "id integer CONSTRAINT note_pkey PRIMARY KEY)";

    private const string Policies =
        "SELECT p.polname || ': ' || obj_description(p.oid, 'pg_policy') FROM pg_policy p "
        + "JOIN pg_class c ON c.oid = p.polrelid WHERE c.relrowsecurity";

    [Test]
    public async Task A_baseline_says_that_a_table_lacks_its_policy_and_a_change_of_the_policy_makes_it()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync(TableByHand);

        var report = await RecorderOf(database, Policed).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes.Count).IsEqualTo(2);
        await Assert.That(report.Notes[0]).Contains("\"note_policy\"");

        await Assert
            .That(report.Notes[1])
            .Contains("'goodb migration script --provider postgres --from 1 --to 1'");

        await Assert.That(await database.RowsAsync(Policies)).IsEmpty();

        var applied = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(Policed, "module app; alter entity Note { rename tenant_id to owner_id }")
        );

        await Assert.That(applied.Refusal?.Message).IsNull();
        await Assert.That((await database.RowsAsync(Policies)).Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_baseline_says_nothing_of_a_policy_that_is_there()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await new MigrationApplier(database.DataSource, "1").ApplyAsync(Directory(Policed));
        await database.ExecuteAsync("DROP SCHEMA goodb CASCADE");

        var report = await RecorderOf(database, Policed).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes).IsEmpty();
        await Assert.That((await database.RowsAsync(Policies)).Count).IsEqualTo(1);
    }

    // What the program would refuse, the baseline says.
    [Test]
    [Arguments("ALTER TABLE app.note DISABLE ROW LEVEL SECURITY")]
    [Arguments("COMMENT ON POLICY note_policy ON app.note IS 'goodb: another'")]
    [Arguments(
        "DROP POLICY note_policy ON app.note; CREATE POLICY note_policy ON app.note FOR SELECT USING (true); "
            + "COMMENT ON POLICY note_policy ON app.note IS '{comment}'"
    )]
    [Arguments(
        "DROP POLICY note_policy ON app.note; CREATE POLICY note_policy ON app.note AS RESTRICTIVE USING (true); "
            + "COMMENT ON POLICY note_policy ON app.note IS '{comment}'"
    )]
    public async Task A_baseline_says_that_a_policy_is_not_the_one_of_the_schema(string change)
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await new MigrationApplier(database.DataSource, "1").ApplyAsync(Directory(Policed));

        var comment = await database.RowsAsync(
            "SELECT obj_description(oid, 'pg_policy') FROM pg_policy"
        );

        await database.ExecuteAsync("DROP SCHEMA goodb CASCADE");

        await database.ExecuteAsync(
            change.Replace("{comment}", comment.Single().Replace("'", "''"))
        );

        var report = await RecorderOf(database, Policed).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert
            .That(string.Join('\n', report.Notes))
            .Contains("is not held by the policy \"note_policy\"");
    }

    // #473: the policy is there and only the comment is missing, which a person writes after comparing the two. Nothing says
    // that they are equal, as nothing compared them: the same is said of one that holds no row apart.
    [Test]
    [Arguments("COMMENT ON POLICY note_policy ON app.note IS NULL")]
    [Arguments("COMMENT ON POLICY note_policy ON app.note IS 'ours'")]
    [Arguments(
        "DROP POLICY note_policy ON app.note; CREATE POLICY note_policy ON app.note USING (true)"
    )]
    public async Task A_policy_without_the_comment_is_told_apart_from_one_that_is_not_there(
        string change
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var directory = Directory(Policed);
        await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);
        await database.ExecuteAsync(change);

        var status = await StatusOfAsync(database, directory);
        var said = status.Divergences.Single();

        await Assert.That(said.Code).IsEqualTo("ORM554");

        await Assert
            .That(said.Message)
            .Contains("\"app\".\"note\" has a policy \"note_policy\" without the comment")
            .And.Contains("its condition was not compared")
            .And.DoesNotContain("is not held by the policy");

        var from = said.Message.IndexOf("COMMENT ON POLICY", StringComparison.Ordinal);

        await database.ExecuteAsync(
            said.Message[from..(said.Message.IndexOf(";'", from, StringComparison.Ordinal))]
        );

        await Assert
            .That((await StatusOfAsync(database, directory)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    // One that the comment would not make the one of the schema is no such case.
    [Test]
    [Arguments(
        "DROP POLICY note_policy ON app.note; CREATE POLICY note_policy ON app.note FOR SELECT USING (true)"
    )]
    [Arguments(
        "DROP POLICY note_policy ON app.note; CREATE POLICY note_policy ON app.note TO pg_monitor USING (true); "
            + "COMMENT ON POLICY note_policy ON app.note IS 'goodb: another'"
    )]
    [Arguments(
        "DROP POLICY note_policy ON app.note; CREATE POLICY note_policy ON app.note TO pg_monitor USING (true)"
    )]
    [Arguments(
        "COMMENT ON POLICY note_policy ON app.note IS NULL; ALTER TABLE app.note DISABLE ROW LEVEL SECURITY"
    )]
    public async Task No_comment_is_offered_for_a_policy_that_it_would_not_make_the_one_of_the_schema(
        string change
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var directory = Directory(Policed);
        await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);
        await database.ExecuteAsync(change);

        var status = await StatusOfAsync(database, directory);

        await Assert
            .That(status.Divergences.Single().Message)
            .Contains("is not held by the policy \"note_policy\"")
            .And.DoesNotContain("COMMENT ON POLICY");
    }

    private static async Task<MigrationStatus> StatusOfAsync(
        AppliedDatabase database,
        PreparedDirectory directory
    ) =>
        await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

    [Test]
    public async Task Removing_a_policy_that_the_database_never_had_is_no_failure()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync(TableByHand);
        await RecorderOf(database, Policed).BaselineAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(
                Policed,
                "module app; alter entity Note { remove postgres::policy(tenant_id == session.tenant_id) }"
            ),
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(await database.RowsAsync(Policies)).IsEmpty();
    }

    // The setting that the policy reads is that of the migration that came last to this database.
    [Test]
    public async Task Two_changes_of_a_setting_in_another_order_are_another_schema()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(("base", Policed), ("second", SecondSetting)));

        var report = await applier.ApplyAsync(
            Directory(("base", Policed), ("first", FirstSetting), ("second", SecondSetting))
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM242");
        await Assert.That(report.Refusal!.Message).Contains("app.first");
        await Assert.That(report.Applied).IsEmpty();
    }

    [Test]
    public async Task Two_policies_added_in_another_order_are_the_same_schema()
    {
        const string low =
            "module app; alter entity Note { add postgres::policy(id <= 100 && tenant_id == session.tenant_id) }";

        const string high =
            "module app; alter entity Note { add postgres::policy(id >= 1 && tenant_id == session.tenant_id) }";

        await using var database = await AppliedDatabase.CreateAsync();

        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(("base", Policed), ("high", high)));

        var report = await applier.ApplyAsync(
            Directory(("base", Policed), ("low", low), ("high", high))
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Applied.Count).IsEqualTo(1);
        await Assert.That((await database.RowsAsync(Policies)).Count).IsEqualTo(1);
    }

    // SQLite keeps no setting, so nothing in its database tells the two orders apart.
    [Test]
    public async Task The_order_of_two_changes_of_a_setting_is_nothing_to_SQLite()
    {
        await using var database = SqliteAppliedDatabase.Create();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(SqliteDirectory(("base", Policed), ("second", SecondSetting)));

        var report = await applier.ApplyAsync(
            SqliteDirectory(("base", Policed), ("first", FirstSetting), ("second", SecondSetting))
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Applied.Count).IsEqualTo(1);
    }

    [Test]
    public async Task SQLite_goes_on_after_a_migration_that_it_has_no_SQL_for_is_marked()
    {
        const string rekeyed =
            "module app; alter entity Note { alter id: Int; alter tenant_id: Uuid @primary }";

        const string another = "module app; create entity Other { id: Int @primary }";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Session + "create " + Members);

        var refused = await database.ApplyAsync(Session + "create " + Members, rekeyed);

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM243");

        var marked = await new MigrationRecorder(
            SqliteDirectory(Session + "create " + Members, rekeyed),
            database.DataSource,
            "1"
        ).MarkAppliedAsync("2");

        await Assert.That(marked.Refusal?.Message).IsNull();
        await database.AppliesAsync(Session + "create " + Members, rekeyed, another, AddText);
    }

    [Test]
    public async Task SQLite_goes_on_after_a_migration_with_a_policy_of_every_database_is_marked()
    {
        const string another = "module app; create entity Other { id: Int @primary }";

        const string narrowed =
            "module app; alter entity Note { remove policy(tenant_id == session.tenant_id); "
            + "add postgres::policy(tenant_id == session.tenant_id) }";

        await using var database = SqliteAppliedDatabase.Create();

        var refused = await database.ApplyAsync(PolicedEverywhere, another);

        await Assert.That(refused.Refusal?.Message).Contains("'policy'");

        await database.ExecuteAsync(
            "CREATE TABLE \"app.note\" (tenant_id TEXT NOT NULL, id INTEGER NOT NULL PRIMARY KEY)"
        );

        var recorder = new MigrationRecorder(
            SqliteDirectory(PolicedEverywhere),
            database.DataSource,
            "1"
        );

        var report = await recorder.BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(string.Join('\n', report.Notes)).Contains("'policy'");

        await database.AppliesAsync(PolicedEverywhere, another, narrowed, AddText);
    }

    private static MigrationRecorder RecorderOf(AppliedDatabase database, string text) =>
        new(Directory(text), database.DataSource, "1");
}
