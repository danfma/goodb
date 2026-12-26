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

    // Whichever takes the lock first, the first migration is recorded once: the baseline records it and the apply has
    // nothing to run, or the apply runs it and the baseline is refused.
    [Test]
    public async Task A_baseline_and_an_apply_that_start_together_record_the_migration_once()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var held = await PostgreSqlMigrationDatabase.Instance.LockAsync(
            database.DataSource,
            CancellationToken.None
        );

        var baseline = Task.Run(async () =>
            await RecorderOf(
                    database,
                    ("base", "create module app; create entity A { id: Int @primary; }")
                )
                .BaselineAsync()
        );

        var apply = Task.Run(async () =>
            await new MigrationApplier(
                PostgreSqlMigrationDatabase.Instance,
                database.DataSource,
                "1"
            ).ApplyAsync(
                Directory(("base", "create module app; create entity A { id: Int @primary; }"))
            )
        );

        await Task.Delay(TimeSpan.FromSeconds(1));
        await Assert.That(baseline.IsCompleted || apply.IsCompleted).IsFalse();
        await held.DisposeAsync();

        var recorded = await baseline;
        var applied = await apply;

        await Assert.That(applied.Refusal?.Message).IsNull();
        await Assert.That(applied.Applied.Count + recorded.Migrations.Count).IsLessThanOrEqualTo(1);

        await Assert
            .That(await database.RowsAsync("SELECT name FROM goodb.migration_history"))
            .IsEquivalentTo(["base"]);
    }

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
