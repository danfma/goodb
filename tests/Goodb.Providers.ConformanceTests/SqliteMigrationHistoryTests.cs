using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>031, "History": <c>goodb_migration_history</c> on SQLite, and the lock of a run.</summary>
public sealed class SqliteMigrationHistoryTests
{
    private const string First = "create module app; create entity Item { id: Int @primary; }";

    private const string Second = "alter entity Item { add name: String?; }";

    private const string Records =
        "SELECT name, position, tool_version, how FROM goodb_migration_history ORDER BY position";

    [Test]
    public async Task Each_migration_is_recorded_with_its_place_and_the_SQL_that_ran()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.AppliesAsync(First, Second);

        await Assert
            .That(await database.RowsAsync(Records))
            .IsEquivalentTo(["m1|1|1.2.3|apply", "m2|2|1.2.3|apply"]);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT count(*) FROM goodb_migration_history WHERE hash LIKE 'sha256:%' "
                        + "AND datetime(applied_at) IS NOT NULL"
                )
            )
            .IsEquivalentTo(["2"]);

        await Assert.That((await database.RecordedSqlAsync())[1]).Contains("ADD COLUMN \"name\"");

        var again = await database.ApplyAsync(First, Second);

        await Assert.That(again.Refusal).IsNull();
        await Assert.That(again.Applied).IsEmpty();
    }

    [Test]
    public async Task A_migration_that_changed_after_it_was_applied_is_refused()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(First);
        var before = await database.EverythingAsync();

        var report = await database.ApplyAsync(First + " sql { SELECT 1 }", Second);

        await Assert.That(report.Refusal).IsNotNull();
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    [Test]
    [Arguments("CREATE TABLE goodb_migration_history (id INTEGER, name TEXT)")]
    [Arguments(
        "CREATE TABLE goodb_migration_history (id INTEGER, name TEXT); INSERT INTO goodb_migration_history VALUES (1, 'x')"
    )]
    public async Task A_table_of_the_name_of_the_history_and_of_another_shape_is_refused(
        string byHand
    )
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.ExecuteAsync(byHand);
        var before = await database.EverythingAsync();

        var report = await database.ApplyAsync(First);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM246");
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    [Test]
    public async Task Two_applications_in_one_database_keep_two_histories()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(First);

        var other = SqliteDirectory(
            "create module other; create entity Thing { id: Int @primary; }"
        );

        var report = await new MigrationApplier(
            SqliteMigrationDatabase.Instance,
            database.DataSource,
            SqliteAppliedDatabase.ToolVersion,
            HistorySchema.From("second")
        ).ApplyAsync(other);

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(await database.RowsAsync("SELECT name FROM second_migration_history"))
            .IsEquivalentTo(["m1"]);

        await Assert.That((await database.RowsAsync(Records)).Count).IsEqualTo(1);
    }

    [Test]
    public async Task An_entity_over_the_table_of_the_history_is_refused_and_nothing_is_applied()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var report = await database.ApplyAsync(
            "create module app; create @table(\"goodb_migration_history\") entity Item { id: Int @primary; }"
        );

        await Assert.That(report.Refusal).IsNotNull();
        await Assert.That(await database.EverythingAsync()).IsEmpty();
    }

    // Pragmas and temporary objects of a connection outlive a migration without a transaction.
    [Test]
    public async Task What_a_migration_leaves_in_its_session_does_not_reach_the_next()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.AppliesAsync(
            First,
            "without transaction; sql { PRAGMA legacy_alter_table = 1 }",
            "without transaction; sql { CREATE TEMP TABLE \"app.item\" (x) }",
            "sql { INSERT INTO \"app.item\" (id) VALUES (1) }"
        );

        await Assert.That(await database.DataAsync("app.item")).IsEquivalentTo(["1"]);
    }

    [Test]
    public async Task A_run_waits_for_the_lock_of_the_one_before()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var held = await SqliteMigrationDatabase.Instance.LockAsync(
            database.DataSource,
            CancellationToken.None
        );

        var waiting = Task.Run(() => database.AppliesAsync(First));
        await Task.Delay(TimeSpan.FromSeconds(1));

        await Assert.That(waiting.IsCompleted).IsFalse();
        await Assert.That(await database.EverythingAsync()).IsEmpty();

        await held.DisposeAsync();
        await waiting.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Test]
    public async Task A_wait_for_the_lock_is_cancelled()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await using var held = await SqliteMigrationDatabase.Instance.LockAsync(
            database.DataSource,
            CancellationToken.None
        );

        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert
            .That(async () =>
                await SqliteMigrationDatabase.Instance.LockAsync(database.DataSource, stop.Token)
            )
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task Runs_that_start_together_apply_each_migration_once()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var reports = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(_ => Task.Run(() => database.ApplyAsync(First, Second)))
        );

        await Assert.That(reports.Select(x => x.Refusal?.Message).OfType<string>()).IsEmpty();
        await Assert.That(reports.Sum(x => x.Applied.Count)).IsEqualTo(2);
    }

    // Without a transaction nothing takes a statement back: the record is made when all of them ran.
    [Test]
    public async Task A_migration_without_a_transaction_that_fails_is_not_recorded()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var report = await database.ApplyAsync(
            First,
            "without transaction; sql { INSERT INTO \"app.item\" (id) VALUES (1) } "
                + "sql { INSERT INTO nowhere VALUES (1) }"
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM251");
        await Assert.That(await database.DataAsync("app.item")).IsEquivalentTo(["1"]);
        await Assert.That((await database.RowsAsync(Records)).Count).IsEqualTo(1);
    }
}
