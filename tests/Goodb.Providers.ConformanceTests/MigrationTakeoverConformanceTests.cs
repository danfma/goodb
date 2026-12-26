using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Recording;
using Goodb.Provider.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031, "baseline": a database of PostgreSQL that has its tables already, also while something else runs on it.
/// </summary>
public sealed class MigrationTakeoverConformanceTests
{
    private const string Base =
        "create module app; create entity A { id: Int @primary; } "
        + "create entity B { id: Int @primary; a: A; code: Int @unique; }";

    private const string Constraints =
        "SELECT conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint "
        + "WHERE connamespace = 'app'::regnamespace ORDER BY 1";

    private const string One = "create module app; create entity A { id: Int @primary; }";

    private const string Alone =
        "CREATE SCHEMA app; CREATE TABLE app.a (id integer CONSTRAINT a_pkey PRIMARY KEY)";

    private const string WaitingForALock =
        "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'";

    private const string Rows = "SELECT id, a_id, code FROM app.b ORDER BY id";

    [Test]
    public async Task A_constraint_under_another_name_is_listed_and_nothing_is_touched()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await CreateByHandAsync(database);
        await database.ExecuteAsync("INSERT INTO app.b (id, a_id, code) VALUES (1, 99, 1)");
        var constraints = await database.RowsAsync(Constraints);
        var rows = await database.RowsAsync(Rows);

        var report = await RecorderOf(database, ("base", Base)).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).IsEquivalentTo(["0001_base"]);
        await Assert.That(string.Join('\n', report.Notes)).Contains("b_a_id_fkey");
        await Assert.That(await database.RowsAsync(Constraints)).IsEquivalentTo(constraints);
        await Assert.That(await database.RowsAsync(Rows)).IsEquivalentTo(rows);
    }

    // A column of another case is another column, and a view is not a table.
    [Test]
    public async Task A_column_of_another_case_and_a_view_are_not_what_is_looked_for()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA app; CREATE TABLE app.a (\"Id\" integer PRIMARY KEY); "
                + "CREATE VIEW app.b AS SELECT 1 AS id, 1 AS a_id, 1 AS code"
        );

        var report = await RecorderOf(database, ("base", Base)).BaselineAsync();

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains("column \"id\" of \"app\".\"a\"");
        await Assert.That(report.Refusal!.Message).Contains("table \"app\".\"b\"");
    }

    // PostgreSQL cuts a name to 63 bytes, the one it keeps and the one it is asked about.
    [Test]
    public async Task A_constraint_with_a_name_over_63_bytes_is_found()
    {
        var name = new string('k', 70);

        var text =
            $"create module app; create entity A {{ id: Int @primary; x: Int @unique(name: \"{name}\"); }}";

        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA app; CREATE TABLE app.a "
                + $"(id integer CONSTRAINT a_pkey PRIMARY KEY, x integer NOT NULL CONSTRAINT {name} UNIQUE)"
        );

        var report = await RecorderOf(database, ("base", text)).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes).IsEmpty();
    }

    [Test]
    public async Task A_baseline_without_a_migration_is_refused()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var report = await RecorderOf(database).BaselineAsync();

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
    }

    [Test]
    public async Task One_of_the_baselines_that_start_together_records_the_migration()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await CreateByHandAsync(database);

        var reports = await Task.WhenAll(
            Enumerable
                .Range(0, 8)
                .Select(_ =>
                    Task.Run(async () => await RecorderOf(database, ("base", Base)).BaselineAsync())
                )
        );

        await Assert.That(reports.Count(x => x.Refusal is null)).IsEqualTo(1);
        await Assert.That(reports.Count(x => x.Refusal?.Code == "ORM250")).IsEqualTo(7);
    }

    // The two take the same lock and read the history under it, so together they are one after the other.
    [Test]
    public async Task A_baseline_waits_for_who_holds_the_lock()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync(Alone);

        var held = await PostgreSqlMigrationDatabase.Instance.LockAsync(
            database.DataSource,
            CancellationToken.None
        );

        var baseline = Task.Run(() => BaselineAsync(database));
        await Task.Delay(TimeSpan.FromSeconds(1));
        await Assert.That(baseline.IsCompleted).IsFalse();
        await held.DisposeAsync();

        await Assert.That((await baseline).Migrations).IsEquivalentTo(["0001_base"]);
    }

    [Test]
    public async Task After_a_baseline_an_apply_has_nothing_to_run()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync(Alone);

        var recorded = await BaselineAsync(database);
        var applied = await ApplyAsync(database);

        await Assert.That(recorded.Migrations).IsEquivalentTo(["0001_base"]);
        await Assert.That(applied.Refusal?.Message).IsNull();
        await Assert.That(applied.Applied).IsEmpty();
    }

    [Test]
    public async Task After_an_apply_a_baseline_is_refused()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var applied = await ApplyAsync(database);
        var recorded = await BaselineAsync(database);

        await Assert.That(applied.Applied).IsEquivalentTo(["0001_base"]);
        await Assert.That(recorded.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(recorded.Refusal!.Message).Contains("already recorded");
    }

    // The second record waits for one of the same name, so the first is there when the baseline is cancelled.
    [Test]
    public async Task A_baseline_cancelled_between_two_records_leaves_none()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync(Alone);

        var recorder = RecorderOf(database, ("base", One), ("more", "sql { SELECT 1 }"));
        await Assert.That((await recorder.BaselineAsync(through: 2)).Refusal?.Message).IsNull();

        await database.ExecuteAsync(
            "CREATE TABLE recorded AS SELECT * FROM goodb.migration_history; DELETE FROM goodb.migration_history"
        );

        await using var holder = await database.DataSource.OpenAsync();
        await holder.BeginAsync();

        await holder.ExecuteAsync(
            new("INSERT INTO goodb.migration_history SELECT * FROM recorded WHERE name = 'more'")
        );

        using var cancellation = new CancellationTokenSource();

        var baseline = Task.Run(async () =>
            await recorder.BaselineAsync(through: 2, cancellation.Token)
        );

        await database.WaitUntilAsync(WaitingForALock);
        await cancellation.CancelAsync();

        await Assert.That(async () => await baseline).Throws<OperationCanceledException>();

        await holder.RollbackAsync();

        await Assert.That(await database.RecordedAsync()).IsEmpty();
        await Assert.That((await recorder.BaselineAsync(through: 2)).Refusal?.Message).IsNull();
    }

    private static async Task<RecordingReport> BaselineAsync(AppliedDatabase database) =>
        await RecorderOf(database, ("base", One)).BaselineAsync();

    private static async Task<ApplyReport> ApplyAsync(AppliedDatabase database) =>
        await new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        ).ApplyAsync(Directory(("base", One)));

    // The foreign key has another name than the files derive.
    private static async Task CreateByHandAsync(AppliedDatabase database) =>
        await database.ExecuteAsync(
            "CREATE SCHEMA app; "
                + "CREATE TABLE app.a (id integer CONSTRAINT a_pkey PRIMARY KEY); "
                + "CREATE TABLE app.b (id integer CONSTRAINT b_pkey PRIMARY KEY, a_id integer NOT NULL, "
                + "code integer NOT NULL CONSTRAINT b_code_key UNIQUE); "
        );

    private static MigrationRecorder RecorderOf(
        AppliedDatabase database,
        params (string Name, string Text)[] migrations
    ) =>
        new(
            Directory(migrations).Directory,
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        );
}
