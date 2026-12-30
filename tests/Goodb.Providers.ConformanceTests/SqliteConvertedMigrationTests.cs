using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.Provider.Sqlite;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>031, "Commands": <c>mark --converted</c> on SQLite, where a rebuild records what the database asked.</summary>
public sealed class SqliteConvertedMigrationTests
{
    private const string First =
        "create module app; create entity Item { id: Int @primary @generated; name: String? }";

    // A row, so that the rebuild keeps the number that the table gave, which no file says.
    private const string Second = "sql { INSERT INTO \"app.item\" (name) VALUES ('a') }";

    private const string Third = "alter entity Item { add unique(name) }";
    private const string Fourth = "alter entity Item { add note: String? }";

    private const string History =
        "SELECT name, position, applied_at, tool_version, how, sql, hash FROM goodb_migration_history ORDER BY position";

    private static readonly string[] Applied = [First, Second, Third, Fourth];

    private static string[] Converted(params string[] texts) =>
        [.. texts.Select(x => "// converted\n" + x)];

    private static MigrationRecorder Recorder(
        SqliteAppliedDatabase database,
        params string[] texts
    ) =>
        new(
            SqliteDirectory(texts),
            database.DataSource,
            "2",
            emptyDatabase: () =>
                GoodbSqlite.CreateDataSource(
                    $"Data Source=empty_{Guid.NewGuid():N};Mode=Memory;Cache=Shared"
                )
        );

    private static async Task<SqliteAppliedDatabase> AppliedAsync()
    {
        var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Applied);

        return database;
    }

    private static string WithoutHash(string row) => row[..row.LastIndexOf('|')];

    [Test]
    public async Task A_history_with_a_rebuild_is_recorded_again_and_only_the_hash_changes()
    {
        await using var database = await AppliedAsync();
        var before = await database.RowsAsync(History);
        var converted = Converted(Applied);

        await Assert.That(before[2]).Contains("goodb_rebuild_app.item");
        await Assert.That(before[2]).Contains("sqlite_sequence");

        var report = await Recorder(database, converted).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).Count().IsEqualTo(4);

        var after = await database.RowsAsync(History);

        await Assert
            .That(after.Select(WithoutHash))
            .IsEquivalentTo(before.Select(WithoutHash).ToList());

        await Assert.That(after[2]).IsNotEqualTo(before[2]);

        var status = await new MigrationStatusReader(
            SqliteDirectory(converted).Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Pending).IsEmpty();
    }

    // In a statement that runs as it is written, in one that is altered in place, and in a rebuild.
    [Test]
    [Arguments(1, "VALUES ('a')", "VALUES ('b')")]
    [Arguments(3, "note: String?", "memo: String?")]
    [Arguments(2, "add unique(name)", "add unique(id, name)")]
    public async Task A_file_with_a_real_change_is_refused_and_nothing_is_written(
        int file,
        string old,
        string replacement
    )
    {
        await using var database = await AppliedAsync();
        var before = await database.RowsAsync(History);
        var changed = Converted(Applied);
        changed[file] = changed[file].Replace(old, replacement);

        var report = await Recorder(database, changed).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");

        await Assert
            .That(report.Refusal!.Message)
            .Contains($"000{file + 1}_m{file + 1} does not run what it ran");

        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
    }

    // What a removal by name drops is found in the database, so the statement that is written does not show it.
    [Test]
    public async Task A_removal_by_name_that_the_file_gained_is_refused()
    {
        string[] applied =
        [
            First,
            "sqlite::sql { ALTER TABLE \"app.item\" ADD CONSTRAINT \"hand\" CHECK (id > 0) }",
            Fourth,
        ];

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(applied);
        var before = await database.RowsAsync(History);
        var changed = Converted(applied);
        changed[2] = changed[2].Replace("String? }", "String?; remove constraint \"hand\" }");

        var report = await Recorder(database, changed).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains("removes the constraint \"hand\"");
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
    }

    // By a script, which writes no removal by name, or of a constraint that no migration made.
    [Test]
    [Arguments("script")]
    [Arguments("apply")]
    public async Task A_removal_by_name_that_the_record_does_not_show_is_refused(string how)
    {
        await using var database = await AppliedAsync();
        await database.ExecuteAsync(
            $"UPDATE goodb_migration_history SET how = '{how}' WHERE name = 'm4'"
        );
        var before = await database.RowsAsync(History);
        var changed = Converted(Applied);
        changed[3] = changed[3].Replace("String? }", "String?; remove constraint \"by_hand\" }");

        var report = await Recorder(database, changed).MarkConvertedAsync([]);

        await Assert.That(report.Refusal!.Message).Contains("\"by_hand\"");
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_record_that_the_database_does_not_write_leaves_all_as_they_were()
    {
        await using var database = await AppliedAsync();
        var before = await database.RowsAsync(History);

        await database.ExecuteAsync(
            "CREATE TRIGGER stop BEFORE UPDATE ON goodb_migration_history WHEN NEW.name = 'm3' "
                + "BEGIN SELECT RAISE(IGNORE); END"
        );

        var report = await Recorder(database, Converted(Applied)).MarkConvertedAsync([]);

        await Assert.That(report.Refusal!.Message).Contains("did not write the record of m3");
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
    }

    [Test]
    public async Task What_a_block_leaves_in_its_session_is_not_there_for_the_next()
    {
        const string Staging = "sqlite::sql { CREATE TEMP TABLE staging (id INTEGER) }";
        string[] applied = [First, Staging, Staging, Second, Third];

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(applied);

        var report = await Recorder(database, Converted(applied)).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    [Test]
    public async Task A_record_without_sql_is_refused_until_it_is_accepted_by_name()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(First);
        await database.ExecuteAsync("UPDATE goodb_migration_history SET how = 'marked', sql = ''");
        var before = await database.RowsAsync(History);
        var recorder = Recorder(database, Converted(First));

        var refused = await recorder.MarkConvertedAsync([]);

        await Assert.That(refused.Refusal!.Message).Contains("--accept m1");
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);

        var accepted = await recorder.MarkConvertedAsync(["0001_m1"]);

        await Assert.That(accepted.Refusal?.Message).IsNull();
        await Assert.That(await database.RowsAsync(History)).IsNotEquivalentTo(before);
    }

    // A record with SQL is compared, whatever is accepted; and a name that is of nothing is a mistake.
    [Test]
    [Arguments("m1")]
    [Arguments("nothing")]
    public async Task Only_a_changed_record_without_sql_is_accepted(string name)
    {
        await using var database = await AppliedAsync();
        var before = await database.RowsAsync(History);

        var report = await Recorder(database, Converted(Applied)).MarkConvertedAsync([name]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains($"'{name}'");
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_record_without_its_file_refuses()
    {
        await using var database = await AppliedAsync();
        var before = await database.RowsAsync(History);

        var report = await Recorder(database, Converted(First, Second, Third))
            .MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM241");
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
    }

    [Test]
    public async Task With_nothing_converted_nothing_is_written()
    {
        await using var database = await AppliedAsync();

        var report = await Recorder(database, Applied).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).IsEmpty();
    }

    [Test]
    public async Task A_run_that_stops_half_way_leaves_the_history_as_it_was()
    {
        await using var database = await AppliedAsync();
        var before = await database.RowsAsync(History);

        await database.ExecuteAsync(
            "CREATE TRIGGER stop BEFORE UPDATE ON goodb_migration_history WHEN NEW.name = 'm3' "
                + "BEGIN SELECT RAISE(ABORT, 'stopped'); END"
        );

        await Assert
            .That(async () => await Recorder(database, Converted(Applied)).MarkConvertedAsync([]))
            .Throws<SqliteException>();

        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
    }
}
