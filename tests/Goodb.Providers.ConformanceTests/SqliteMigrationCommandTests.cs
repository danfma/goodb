using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>031, "Commands": <c>script</c>, <c>status</c>, <c>baseline</c> and <c>mark</c> on SQLite.</summary>
public sealed class SqliteMigrationCommandTests
{
    private const string First =
        "create module app; create entity Item { id: Int @primary; code: String? @unique }; "
        + "create entity Note { id: Int @primary; item: Item }";

    private const string Second =
        "alter entity Item { add name: String = \"n\" }; "
        + "sql { INSERT INTO \"app.item\" (id, name) VALUES (1, 'a'); INSERT INTO \"app.note\" (id, item_id) VALUES (1, 1) }";

    private const string Third =
        "alter entity Note { drop item }; create entity Tag { id: Int @primary; total: Decimal }";

    private const string Records =
        "SELECT name, position, how FROM goodb_migration_history ORDER BY position";

    private const string Tables =
        "CREATE TABLE \"app.item\" (\"id\" INTEGER NOT NULL PRIMARY KEY, \"code\" TEXT UNIQUE); "
        + "CREATE TABLE \"APP.NOTE\" (\"ID\" INTEGER NOT NULL PRIMARY KEY, \"item_id\" INTEGER NOT NULL); "
        + "INSERT INTO \"app.item\" VALUES (7, 'x')";

    private static ScriptReport Script(
        IReadOnlyList<string> texts,
        int from = 1,
        int to = int.MaxValue
    ) =>
        MigrationScript.Write(
            SqliteDirectory([.. texts]).Sequence,
            SqliteAppliedDatabase.ToolVersion,
            from,
            to,
            allowDestructive: true
        );

    private static MigrationRecorder Recorder(
        SqliteAppliedDatabase database,
        params string[] texts
    ) => new(SqliteDirectory(texts), database.DataSource, SqliteAppliedDatabase.ToolVersion);

    private static async Task<MigrationStatus> StatusAsync(
        SqliteAppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationStatusReader(
            SqliteDirectory(texts).Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

    // SQL written for one database cannot be given to the other: what is prepared says which it is for.
    [Test]
    public async Task What_is_prepared_says_the_database_it_is_for()
    {
        var sqlite = SqliteDirectory(First);
        var postgres = LanguageMigrations.Directory(First);

        await Assert.That(sqlite.Database.Name).IsEqualTo("sqlite");
        await Assert.That(sqlite.Sequence.Database.Name).IsEqualTo("sqlite");
        await Assert.That(postgres.Database.Name).IsEqualTo("postgres");
        await Assert.That(postgres.Sequence.Database.Name).IsEqualTo("postgres");
    }

    [Test]
    public async Task A_script_gives_what_apply_gives_and_a_second_run_changes_nothing()
    {
        await using var scripted = SqliteAppliedDatabase.Create();
        await using var applied = SqliteAppliedDatabase.Create();
        var script = Script([First, Second, Third]).Script!;

        await Assert.That(script).Contains("sqlite3 -bail");
        await Assert.That(script).Contains("goodb_decimal");

        await Assert.That(await scripted.RunScriptAsync(script)).IsEqualTo(string.Empty);
        await applied.AppliesAsync(First, Second, Third);

        foreach (var table in new[] { "app.item", "app.note", "app.tag" })
        {
            await Assert
                .That(await scripted.DataAsync(table))
                .IsEquivalentTo(await applied.DataAsync(table));
        }

        await Assert.That(await scripted.DifferenceAsync(First, Second, Third)).IsEmpty();

        await Assert
            .That(await scripted.RecordedSqlAsync())
            .IsEquivalentTo(await applied.RecordedSqlAsync());

        var before = await scripted.EverythingAsync();

        await Assert.That(await scripted.RunScriptAsync(script)).Contains("UNIQUE");
        await Assert.That(await scripted.EverythingAsync()).IsEquivalentTo(before);
        await Assert.That((await scripted.ApplyAsync(First, Second, Third)).Applied).IsEmpty();

        await Assert
            .That(await scripted.RowsAsync("SELECT DISTINCT how FROM goodb_migration_history"))
            .IsEquivalentTo(["script"]);
    }

    [Test]
    public async Task Without_the_one_before_it_nothing_of_a_block_takes_effect()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(First);
        var before = await database.EverythingAsync();

        var said = await database.RunScriptAsync(Script([First, Second, Third], from: 3).Script!);

        await Assert.That(said).Contains("m2 has to be applied first");
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_rebuild_cannot_be_scripted()
    {
        var report = Script([First, "alter entity Item { alter code: String? }"]);

        await Assert.That(report.Script).IsNull();
        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM243");
        await Assert.That(report.Refusal?.Message).Contains("app.item");

        // What comes before it is written.
        await Assert
            .That(Script([First, "alter entity Item { alter code: String? }"], to: 1).Script)
            .IsNotNull();
    }

    [Test]
    [Arguments("ALTER TABLE \"app.note\" ADD COLUMN legacy TEXT", "no migration declares")]
    [Arguments(
        "CREATE TABLE audit (n INTEGER REFERENCES \"app.note\" (id)); INSERT INTO audit VALUES (1)",
        "leaves"
    )]
    [Arguments("CREATE VIEW v AS SELECT * FROM \"APP.NOTE\"", "refers to")]
    [Arguments(
        "CREATE TABLE t (i INT); CREATE TRIGGER w AFTER INSERT ON t BEGIN DELETE FROM \"app.note\" WHERE id = new.i; END",
        "refers to"
    )]
    public async Task A_script_stops_before_it_loses_what_no_migration_declares(
        string byHand,
        string said
    )
    {
        const string Drop = "drop entity Note";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(First, Second);
        await database.ExecuteAsync(byHand);
        var before = await database.EverythingAsync();

        var error = await database.RunScriptAsync(Script([First, Second, Drop], from: 3).Script!);

        await Assert.That(error).Contains(said);
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    // SQLite folds the letters of ASCII alone, also in 'lower': a name folded in another way would not be found.
    [Test]
    public async Task A_script_finds_a_view_over_a_table_whose_name_is_not_ascii()
    {
        const string Note =
            "create module app; create @table(\"NOTÉ\") entity Note { id: Int @primary; code: Int @column(\"CODÉ\") }";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Note);

        var table = (
            await database.RowsAsync(
                "SELECT name FROM sqlite_schema WHERE type = 'table' AND name LIKE '%NOT%'"
            )
        )[0];

        var script = Script([Note, "drop entity Note"], from: 2).Script!;

        await database.ExecuteAsync($"CREATE VIEW v AS SELECT * FROM \"{table}\"");
        await Assert.That(await database.RunScriptAsync(script)).Contains("refers to");

        await database.ExecuteAsync("DROP VIEW v");
        await Assert.That(await database.RunScriptAsync(script)).IsEqualTo(string.Empty);
    }

    // A reference that is renamed keeps the name of its key, which a new one of the old name then takes too. Dropped by
    // that name, the key that goes is the first.
    [Test]
    public async Task A_script_does_not_drop_the_key_of_another_reference()
    {
        const string Family =
            "create module app; create entity Parent { id: Int @primary }; "
            + "create entity Child { id: Int @primary }";

        const string Added = "alter entity Child { add a: Parent? }";
        const string Renamed = "alter entity Child { rename a to b; add a: Parent? }";
        const string Keep = "alter entity Child { keep a }";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Family, Added, Renamed);
        var before = await database.EverythingAsync();

        var said = await database.RunScriptAsync(
            Script([Family, Added, Renamed, Keep], from: 4).Script!
        );

        await Assert.That(said).Contains("is not the foreign key of a_id alone");
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);

        // 'apply' looks, and makes the table again.
        await database.AppliesAsync(Family, Added, Renamed, Keep);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT \"from\" FROM pragma_foreign_key_list('app.child')"
                )
            )
            .IsEquivalentTo(["b_id"]);
    }

    [Test]
    public async Task A_script_drops_a_check_and_a_key_that_are_as_the_files_say()
    {
        const string Family =
            "create module app; create entity Parent { id: Int @primary }; "
            + "create entity Child { id: Int @primary; a: Parent?; n: Int @min(0) }";

        const string Change = "alter entity Child { keep a; alter n: Int }";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Family);

        var said = await database.RunScriptAsync(Script([Family, Change], from: 2).Script!);

        await Assert.That(said).IsEqualTo(string.Empty);
        await Assert.That(await database.TableSqlAsync("app.child")).DoesNotContain("CONSTRAINT");
    }

    // SQLite would drop the NOT NULL, which comes first or is all that has the name.
    [Test]
    [Arguments("CONSTRAINT \"item_n_min\" NOT NULL,", true, "is not the check alone")]
    [Arguments("CONSTRAINT item_n_min NOT NULL,", true, "is not the check alone")]
    [Arguments("CONSTRAINT \"item_n_min\" NOT NULL,", false, "has not one check")]
    public async Task A_script_does_not_drop_another_constraint_of_the_name_of_a_check(
        string byHand,
        bool hasTheCheck,
        string stops
    )
    {
        const string One =
            "create module app; create entity Item { id: Int @primary; n: Int @min(0) }";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(One);

        await database.RewriteAsync(
            "app.item",
            x =>
            {
                var named = x.Replace("\"n\" INTEGER NOT NULL,", "\"n\" INTEGER " + byHand);

                return hasTheCheck
                    ? named
                    : named.Replace(", CONSTRAINT \"item_n_min\" CHECK (\"n\" >= 0)", "");
            }
        );

        var sql = await database.TableSqlAsync("app.item");
        await Assert.That(sql.Contains(byHand[..^1])).IsTrue();
        await Assert.That(sql.Contains("CHECK")).IsEqualTo(hasTheCheck);
        var before = await database.EverythingAsync();

        var said = await database.RunScriptAsync(
            Script([One, "alter entity Item { alter n: Int }"], from: 2).Script!
        );

        await Assert.That(said).Contains(stops);
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    // SQLite never had the pattern, so there is nothing to drop.
    [Test]
    public async Task A_pattern_that_goes_leaves_nothing_to_drop()
    {
        const string One =
            "create module app; create entity Item { id: Int @primary; code: String @regex(\"^a\") }";

        const string Change = "alter entity Item { alter code: String }";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(One);

        var script = Script([One, Change], from: 2).Script!;

        await Assert.That(script).DoesNotContain("DROP CONSTRAINT");
        await Assert.That(await database.RunScriptAsync(script)).IsEqualTo(string.Empty);
        await Assert.That(await database.DifferenceAsync(One, Change)).IsEmpty();
    }

    // The plain shell has all that these need: names that a change goes through are not of the provider.
    [Test]
    public async Task A_script_does_not_ask_for_the_provider_without_need()
    {
        var script = Script(
            [
                First,
                "create entity Pair { id: Int @primary; a: Int; b: Int }",
                "alter entity Pair { rename a to c; rename b to a; rename c to b }",
            ],
            from: 2
        ).Script!;

        await Assert.That(script).Contains("goodb_aside");
        await Assert.That(script).DoesNotContain("goodb_decimal");
    }

    [Test]
    public async Task A_block_without_a_transaction_records_last_and_runs_once()
    {
        const string Alone =
            "without transaction; sql { INSERT INTO \"app.item\" (id) VALUES (9) }";

        await using var database = SqliteAppliedDatabase.Create();
        var script = Script([First, Alone]).Script!;

        await Assert.That(await database.RunScriptAsync(script)).IsEqualTo(string.Empty);

        var said = await database.RunScriptAsync(Script([First, Alone], from: 2).Script!);

        await Assert.That(said).Contains("m2 is applied already");
        await Assert.That(await database.DataAsync("app.item")).IsEquivalentTo(["NULL|9"]);
    }

    [Test]
    public async Task A_script_stops_at_a_history_of_another_shape()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.ExecuteAsync("CREATE TABLE goodb_migration_history (id INTEGER)");
        var before = await database.EverythingAsync();

        var said = await database.RunScriptAsync(Script([First]).Script!);

        await Assert.That(said).Contains("earlier version");
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    [Test]
    public async Task Status_reads_beside_a_run_and_creates_nothing()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await using var held = await SqliteMigrationDatabase.Instance.LockAsync(
            database.DataSource,
            CancellationToken.None
        );

        var status = await StatusAsync(database, First, Second).WaitAsync(TimeSpan.FromSeconds(30));

        await Assert.That(status.Pending).IsEquivalentTo(["0001_m1", "0002_m2"]);
        await Assert.That(await database.EverythingAsync()).IsEmpty();
    }

    [Test]
    public async Task Status_says_what_is_pending_and_what_diverged()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(First);

        var pending = await StatusAsync(database, First, Second);
        var diverged = await StatusAsync(database, First + "; sql { SELECT 1 }");

        await Assert.That(pending.Pending).IsEquivalentTo(["0002_m2"]);
        await Assert.That(pending.Standing).IsEqualTo(Standing.Pending);
        await Assert.That(diverged.Standing).IsEqualTo(Standing.Diverged);
    }

    [Test]
    public async Task A_baseline_records_a_database_that_has_the_tables_and_apply_goes_on()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.ExecuteAsync(Tables);
        var items = await database.DataAsync("app.item");

        var report = await Recorder(database, First, Third).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(await database.DataAsync("app.item")).IsEquivalentTo(items);

        await Assert.That(await database.RowsAsync(Records)).IsEquivalentTo(["m1|1|baseline"]);

        // The foreign key that the tables were made without.
        await Assert.That(report.Notes.Count).IsEqualTo(1);
        await Assert.That(report.Notes[0]).Contains("app.item");

        await database.AppliesAsync(First, Third);
        await Assert.That(await database.DataAsync("app.item")).IsEquivalentTo(items);
    }

    [Test]
    [Arguments("DROP TABLE \"APP.NOTE\"", "table \"app.note\"")]
    [Arguments("ALTER TABLE \"app.item\" RENAME COLUMN code TO other", "column \"code\"")]
    public async Task A_baseline_names_what_is_missing_and_records_nothing(
        string change,
        string missing
    )
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.ExecuteAsync(Tables);
        await database.ExecuteAsync(change);
        var before = await database.EverythingAsync();

        var report = await Recorder(database, First).BaselineAsync();

        await Assert.That(report.Refusal?.Message).Contains(missing);
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_history_with_a_migration_refuses_a_baseline()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(First);

        var report = await Recorder(database, First, Second).BaselineAsync(through: 2);

        await Assert.That(report.Refusal).IsNotNull();
        await Assert.That((await database.RowsAsync(Records)).Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_migration_is_marked_applied_and_forgotten_without_running_it()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(First);

        var marked = await Recorder(database, First, Second).MarkAppliedAsync("2");

        await Assert.That(marked.Refusal?.Message).IsNull();
        await Assert.That(await database.DataAsync("app.item")).IsEmpty();

        await Assert
            .That(await database.RowsAsync(Records))
            .IsEquivalentTo(["m1|1|apply", "m2|2|marked"]);

        var forgotten = await Recorder(database, First, Second).ForgetAsync("m2");

        await Assert.That(forgotten.Refusal?.Message).IsNull();
        await Assert.That((await database.RowsAsync(Records)).Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_forget_that_leaves_a_history_that_does_not_replay_changes_nothing()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(First, Second);
        var recorder = Recorder(database, First, Second);
        var before = await database.RowsAsync(Records);

        var refused = await recorder.ForgetAsync("m1");

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(refused.Refusal!.Message).Contains("from the last one back: m2");
        await Assert.That(await database.RowsAsync(Records)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_history_that_lost_a_record_is_told_how_to_record_again()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(First, Second);
        await database.ExecuteAsync("DELETE FROM goodb_migration_history WHERE name = 'm1'");

        var report = await database.ApplyAsync(First, Second);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM242");
        await Assert.That(report.Refusal!.Message).Contains("from the last record back to m2");
        await Assert.That(report.Refusal.Message).DoesNotContain("Create the database again");

        var recorder = Recorder(database, First, Second);

        await Assert.That((await recorder.ForgetAsync("m2")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("m1")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("m2")).Refusal).IsNull();
        await Assert.That((await database.ApplyAsync(First, Second)).Refusal).IsNull();
    }

    [Test]
    public async Task A_migration_that_cannot_come_next_is_not_marked()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var report = await Recorder(database, First, Second).MarkAppliedAsync("2");

        await Assert
            .That(report.Refusal?.Message)
            .Contains("'goodb migration script --provider sqlite --from 1 --to 1'");

        await Assert.That(await database.EverythingAsync()).IsEmpty();
    }
}
