using Goodb.Abstractions.Providers;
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

    private static ConvertedMigrationRecorder Recorder(
        SqliteAppliedDatabase database,
        params string[] texts
    ) => Recorder(database.DataSource, texts);

    private static ConvertedMigrationRecorder Recorder(IDataSource source, params string[] texts) =>
        new(SqliteDirectory(texts), source, emptyDatabase: SqliteAppliedDatabase.EmptyInMemory);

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

    private const string TwoTables =
        "create module app; create entity Item { id: Int @primary; name: String? }; "
        + "create entity Tag { id: Int @primary; name: String? }";

    private const string HandOnItem =
        "sqlite::sql { ALTER TABLE \"app.item\" ADD CONSTRAINT \"hand\" CHECK (id > 0) }";

    private const string RemovedFromItem = "alter entity Item { remove constraint \"hand\" }";

    // The drop of one table, once, shows no removal of another table, nor a second one of the same.
    [Test]
    [Arguments("Tag")]
    [Arguments("Item")]
    public async Task A_drop_that_the_record_shows_is_of_one_removal_alone(string gained)
    {
        string[] applied = [TwoTables, HandOnItem, RemovedFromItem];

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(applied);

        await database.ExecuteAsync(
            "ALTER TABLE \"app.tag\" ADD CONSTRAINT \"hand\" CHECK (id > 0)"
        );

        var before = await database.RowsAsync(History);
        var changed = Converted(applied);
        changed[2] += $"\nalter entity {gained} {{ remove constraint \"hand\" }}";

        var report = await Recorder(database, changed).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains("removes the constraint \"hand\"");
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
    }

    // Also where the text of another block ends the text of that one.
    [Test]
    [Arguments("sqlite::sql { ALTER TABLE \"app.item\" DROP CONSTRAINT \"hand\" }")]
    [Arguments(
        "sqlite::sql { SELECT 1 }\n"
            + "sqlite::sql { /* ALTER TABLE \"app.item\" DROP CONSTRAINT \"hand\"; */ SELECT 1 }"
    )]
    public async Task A_drop_in_the_text_of_a_block_shows_no_removal_by_name(string blocks)
    {
        string[] applied =
        [
            First,
            HandOnItem,
            blocks + "\nmodule app\nalter entity Item { add note: String? }",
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

    [Test]
    public async Task A_removal_by_name_that_the_record_shows_is_recorded_again()
    {
        string[] applied = [TwoTables, HandOnItem, RemovedFromItem];

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(applied);

        var report = await Recorder(database, Converted(applied)).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).Count().IsEqualTo(3);
    }

    // The checkout changes the line ends, which the hash does not count; a change of what a block says is still one.
    [Test]
    [Arguments("\n", "\r\n")]
    [Arguments("\r\n", "\n")]
    public async Task Other_line_ends_are_no_change(string applied, string converted)
    {
        const string Block = "sqlite::sql {\n  INSERT INTO \"app.item\" (name)\n  VALUES ('a')\n}";

        string[] texts = [First, Block];

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync([.. texts.Select(x => x.Replace("\n", applied))]);
        var before = await database.RowsAsync(History);

        var checkedOut = Converted(texts).Select(x => x.Replace("\n", converted)).ToArray();
        string[] changed = [checkedOut[0], checkedOut[1].Replace("VALUES ('a')", "VALUES ('b')")];

        var refused = await Recorder(database, changed).MarkConvertedAsync([]);

        await Assert.That(refused.Refusal!.Message).Contains("0002_m2 does not run what it ran");
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);

        var report = await Recorder(database, checkedOut).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).Count().IsEqualTo(2);
    }

    // As with a wrong '--history-schema' or connection.
    [Test]
    [Arguments(false, "there is no migration history there")]
    [Arguments(true, "the history there has no migration")]
    public async Task A_database_without_recorded_migrations_is_refused(bool hasTable, string said)
    {
        await using var database = SqliteAppliedDatabase.Create();

        if (hasTable)
        {
            await database.AppliesAsync(First);
            await database.ExecuteAsync("DELETE FROM goodb_migration_history");
        }

        var report = await Recorder(database, Converted(First)).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains(said);
        await Assert.That(report.Refusal.Message).Contains("--history-schema");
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

    // What is compared is what the history has, and not what the file would have written by then.
    [Test]
    [Arguments("m2", "(''a'')", "(''z'')")]
    [Arguments("m3", "DROP TABLE", "DROP TABLE IF EXISTS")]
    [Arguments("m4", "note", "memo")]
    public async Task A_record_of_other_sql_than_the_file_runs_is_refused(
        string name,
        string ran,
        string recorded
    )
    {
        await using var database = await AppliedAsync();

        await database.ExecuteAsync(
            $"UPDATE goodb_migration_history SET sql = replace(sql, '{ran}', '{recorded}') WHERE name = '{name}'"
        );

        var before = await database.RowsAsync(History);

        var report = await Recorder(database, Converted(Applied)).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains($"_{name} does not run what it ran");
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_migration_without_a_transaction_before_a_rebuild_is_recorded_again()
    {
        string[] applied =
        [
            First,
            "without transaction;\nsqlite::sql { CREATE INDEX by_hand ON \"app.item\" (name) }",
            Third,
        ];

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(applied);

        var report = await Recorder(database, Converted(applied)).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).Count().IsEqualTo(3);
    }

    // All databases in memory share one lock, which the one of the history holds by then.
    [Test]
    public async Task A_history_in_memory_does_not_wait_for_itself()
    {
        await using var source = GoodbSqlite.CreateDataSource(
            $"Data Source=history_{Guid.NewGuid():N};Mode=Memory;Cache=Shared"
        );

        var applied = await new MigrationApplier(source, "1").ApplyAsync(
            SqliteDirectory(Applied),
            allowDestructive: true
        );

        await Assert.That(applied.Refusal?.Message).IsNull();

        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var report = await Recorder(source, Converted(Applied))
            .MarkConvertedAsync([], patience.Token);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).Count().IsEqualTo(4);
    }

    private static readonly string[] ThreeFiles =
    [
        "create module app; create entity Item { id: Int @primary; price: Int }",
        "module app\ncreate view Listed { from i in Item where i.price > 1 select { i.id } }",
        "create entity app.Region { id: Int @primary }",
    ];

    // As an older version would have written it: this one gives no such comment.
    private static async Task<SqliteAppliedDatabase> AppliedWithOtherSqlAsync(params string[] names)
    {
        var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(ThreeFiles);

        foreach (var name in names)
        {
            await database.ExecuteAsync(
                $"UPDATE goodb_migration_history SET sql = '/* older {name} */ ' || sql WHERE name = '{name}'"
            );
        }

        return database;
    }

    // The report of #408.
    [Test]
    public async Task A_migration_with_other_sql_is_accepted_by_name_and_the_others_keep_their_proof()
    {
        await using var fresh = await AppliedWithOtherSqlAsync();
        await using var database = await AppliedWithOtherSqlAsync("m2");
        var before = await database.RowsAsync(History);
        string[] converted = Converted(ThreeFiles);

        var refused = await Recorder(database, converted).MarkConvertedAsync([]);

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(refused.Refusal!.Message).Contains("0002_m2 does not run what it ran");
        await Assert.That(refused.Refusal.Message).Contains("/* older m2 */ CREATE");

        await Assert
            .That(refused.Refusal.Message)
            .Contains("'goodb migration mark --converted --accept m2'");

        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);

        var report = await Recorder(database, converted).MarkConvertedAsync(["m2"]);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).IsEquivalentTo(["0001_m1", "0002_m2", "0003_m3"]);
        var said = string.Join('\n', report.Notes);
        await Assert.That(said).Contains("/* older m2 */ CREATE");
        await Assert.That(said).Contains("'goodb migration status'");

        const string Sql = "SELECT name, sql FROM goodb_migration_history ORDER BY position";

        await Assert.That(await database.RowsAsync(Sql)).IsEquivalentTo(await fresh.RowsAsync(Sql));

        var after = await database.RowsAsync(History);

        // The date and the command of the record stay.
        await Assert.That(after[1].Split("|CREATE")[0]).IsEqualTo(before[1].Split("|/*")[0]);

        string[] again = [.. converted.Select(x => "// again\n" + x)];
        var next = await Recorder(database, again).MarkConvertedAsync([]);

        await Assert.That(next.Refusal?.Message).IsNull();
        await Assert.That(next.Migrations).Count().IsEqualTo(3);

        var status = await new MigrationStatusReader(
            SqliteDirectory(again).Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Pending).IsEmpty();
        await Assert.That(status.Warnings).IsEmpty();
    }

    // A name of a proven migration, and one that is accepted while another one is not.
    [Test]
    [Arguments("m2,m3", "'m3'")]
    [Arguments("m2,nothing", "'nothing'")]
    public async Task A_name_that_needs_no_acceptance_is_refused(string names, string said)
    {
        await using var database = await AppliedWithOtherSqlAsync("m2");
        var before = await database.RowsAsync(History);
        string[] converted = Converted(ThreeFiles);

        var report = await Recorder(database, converted).MarkConvertedAsync(names.Split(','));

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains(said);
        await Assert.That(report.Refusal.Message).Contains("needs no acceptance");
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
    }

    [Test]
    public async Task Both_kinds_of_acceptance_are_told_apart_and_are_in_one_command()
    {
        await using var database = await AppliedWithOtherSqlAsync("m2", "m3");

        await database.ExecuteAsync(
            "UPDATE goodb_migration_history SET how = 'marked', sql = '' WHERE name = 'm1'"
        );

        var before = await database.RowsAsync(History);
        string[] converted = Converted(ThreeFiles);
        var recorder = Recorder(database, converted);

        // What is accepted already is in the command too.
        foreach (var accepted in new string[][] { [], ["m2"], ["0003_m3", "m1"] })
        {
            var refused = await recorder.MarkConvertedAsync(accepted);

            await Assert
                .That(refused.Refusal!.Message)
                .Contains("'goodb migration mark --converted --accept m1,m2,m3'");

            await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
        }

        var all = (await recorder.MarkConvertedAsync([])).Refusal!.Message;

        await Assert.That(all).Contains("/* older m2 */");
        await Assert.That(all).Contains("/* older m3 */");
        await Assert.That(all).Contains("nothing shows that their files changed nothing: m1.");

        var report = await recorder.MarkConvertedAsync(["m1", "m2", "m3"]);

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT name FROM goodb_migration_history WHERE how = 'marked' AND sql = ''"
                )
            )
            .IsEquivalentTo(["m1"]);
    }

    // What a person wrote, and what a rebuild writes, which only a run on an empty database gives.
    [Test]
    [Arguments("m2", "(''a'')", "(''z'')", "VALUES ('z')")]
    [Arguments("m3", "DROP TABLE", "DROP TABLE IF EXISTS", "DROP TABLE IF EXISTS")]
    public async Task Other_sql_of_a_block_or_a_rebuild_is_accepted_and_proven_from_then_on(
        string name,
        string ran,
        string recorded,
        string shown
    )
    {
        await using var database = await AppliedAsync();

        await database.ExecuteAsync(
            $"UPDATE goodb_migration_history SET sql = replace(sql, '{ran}', '{recorded}') WHERE name = '{name}'"
        );

        var report = await Recorder(database, Converted(Applied)).MarkConvertedAsync([name]);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(string.Join('\n', report.Notes)).Contains(shown);

        await Assert
            .That(string.Join('\n', await database.RecordedSqlAsync()))
            .DoesNotContain(shown);

        var next = await Recorder(database, Converted(Converted(Applied))).MarkConvertedAsync([]);

        await Assert.That(next.Refusal?.Message).IsNull();
        await Assert.That(next.Migrations).Count().IsEqualTo(4);
    }

    // No name makes up for SQL that nobody can look at.
    [Test]
    public async Task What_cannot_be_run_to_be_compared_is_not_accepted()
    {
        string[] applied = [First, "sqlite::sql { INSERT INTO by_hand VALUES (1) }", Third];

        await using var database = SqliteAppliedDatabase.Create();
        await database.ExecuteAsync("CREATE TABLE by_hand (id INTEGER)");
        await database.AppliesAsync(applied);
        var before = await database.RowsAsync(History);

        var report = await Recorder(database, Converted(applied)).MarkConvertedAsync(["m3"]);

        await Assert.That(report.Refusal!.Message).Contains("could not be compared");
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
    }

    // The run on an empty database drops nothing there, so what it writes would be refused by the next conversion.
    [Test]
    public async Task A_removal_of_a_constraint_that_no_migration_made_is_not_accepted()
    {
        string[] applied = [First, "alter entity Item { remove constraint \"by_hand\" }"];

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(First);

        await database.ExecuteAsync(
            "ALTER TABLE \"app.item\" ADD CONSTRAINT \"by_hand\" CHECK (id > 0)"
        );

        await database.AppliesAsync(applied);
        var before = await database.RowsAsync(History);
        await Assert.That(before[1]).Contains("DROP CONSTRAINT \"by_hand\"");

        var report = await Recorder(database, Converted(applied)).MarkConvertedAsync(["m2"]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains("which no migration makes");
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo(before);
    }
}
