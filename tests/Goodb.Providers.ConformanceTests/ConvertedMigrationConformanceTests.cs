using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>031, "Commands": <c>mark --converted</c> on PostgreSQL.</summary>
public sealed class ConvertedMigrationConformanceTests
{
    private const string First = "create module app; create entity app.C { id: Int @primary }";
    private const string Second = "alter entity app.C { add x: String = \"n\" }";

    private const string History =
        "SELECT name, position, applied_at, tool_version, how, sql, hash FROM goodb.migration_history ORDER BY position";

    private static string Converted(string text) => "// converted\n" + text;

    private static ConvertedMigrationRecorder Recorder(
        AppliedDatabase database,
        params string[] texts
    ) => new(LanguageMigrations.Directory(texts), database.DataSource);

    private static async Task<List<string>> HistoryAsync(AppliedDatabase database)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(History, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            rows.Add(
                string.Join(
                    '|',
                    Enumerable.Range(0, reader.FieldCount).Select(x => reader.GetValue(x))
                )
            );
        }

        return rows;
    }

    private static async Task ExecuteAsync(AppliedDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<AppliedDatabase> AppliedAsync()
    {
        var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(First, Second)
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        return database;
    }

    private static string WithoutHash(string row) => row[..row.LastIndexOf('|')];

    [Test]
    public async Task Converted_files_are_recorded_again_and_only_the_hash_changes()
    {
        await using var database = await AppliedAsync();
        var before = await HistoryAsync(database);
        string[] converted = [Converted(First), Converted(Second)];

        var report = await Recorder(database, converted).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).IsEquivalentTo(["0001_m1", "0002_m2"]);

        var after = await HistoryAsync(database);

        await Assert
            .That(after.Select(WithoutHash))
            .IsEquivalentTo(before.Select(WithoutHash).ToList());

        await Assert.That(after[0]).IsNotEqualTo(before[0]);

        var status = await new MigrationStatusReader(
            LanguageMigrations.Directory(converted).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Pending).IsEmpty();
    }

    [Test]
    public async Task A_file_with_a_real_change_is_refused_and_nothing_is_written()
    {
        await using var database = await AppliedAsync();
        var before = await HistoryAsync(database);

        var report = await Recorder(database, Converted(First), Second.Replace("\"n\"", "\"m\""))
            .MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains("0002_m2 does not run what it ran");
        await Assert.That(report.Refusal.Message).Contains("'m'");
        await Assert.That(report.Migrations).IsEmpty();
        await Assert.That(await HistoryAsync(database)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_history_schema_that_has_no_history_is_refused()
    {
        await using var database = await AppliedAsync();
        var before = await HistoryAsync(database);

        var recorder = new ConvertedMigrationRecorder(
            LanguageMigrations.Directory(Converted(First), Converted(Second)),
            database.DataSource,
            HistorySchema.From("elsewhere")
        );

        var report = await recorder.MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains("there is no migration history there");
        await Assert.That(await HistoryAsync(database)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_record_that_the_database_does_not_write_leaves_all_as_they_were()
    {
        await using var database = await AppliedAsync();
        var before = await HistoryAsync(database);

        await ExecuteAsync(
            database,
            "CREATE FUNCTION goodb.keep() RETURNS trigger LANGUAGE plpgsql AS "
                + "$$ BEGIN IF NEW.name = 'm2' THEN RETURN NULL; END IF; RETURN NEW; END $$; "
                + "CREATE TRIGGER keep BEFORE UPDATE ON goodb.migration_history "
                + "FOR EACH ROW EXECUTE FUNCTION goodb.keep()"
        );

        var report = await Recorder(database, Converted(First), Converted(Second))
            .MarkConvertedAsync([]);

        await Assert.That(report.Refusal!.Message).Contains("did not write the record of m2");
        await Assert.That(await HistoryAsync(database)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_run_that_stops_half_way_leaves_the_history_as_it_was()
    {
        await using var database = await AppliedAsync();
        var before = await HistoryAsync(database);

        await ExecuteAsync(
            database,
            "CREATE FUNCTION goodb.stop() RETURNS trigger LANGUAGE plpgsql AS "
                + "$$ BEGIN IF NEW.name = 'm2' THEN RAISE EXCEPTION 'stopped'; END IF; RETURN NEW; END $$; "
                + "CREATE TRIGGER stop BEFORE UPDATE ON goodb.migration_history "
                + "FOR EACH ROW EXECUTE FUNCTION goodb.stop()"
        );

        await Assert
            .That(async () =>
                await Recorder(database, Converted(First), Converted(Second)).MarkConvertedAsync([])
            )
            .Throws<PostgresException>();

        await Assert.That(await HistoryAsync(database)).IsEquivalentTo(before);
    }

    // What is compared is what the history has, and not what the file would have written by then.
    [Test]
    public async Task A_record_of_other_sql_than_the_file_runs_is_refused()
    {
        await using var database = await AppliedAsync();

        await ExecuteAsync(
            database,
            "UPDATE goodb.migration_history SET sql = replace(sql, '''n''', '''m''') WHERE name = 'm2'"
        );

        var before = await HistoryAsync(database);

        var report = await Recorder(database, Converted(First), Converted(Second))
            .MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains("0002_m2 does not run what it ran");
        await Assert.That(await HistoryAsync(database)).IsEquivalentTo(before);
    }

    // The number that a rebuild of SQLite keeps is no text of PostgreSQL, where only a person can have written it.
    [Test]
    public async Task A_number_that_sqlite_alone_keeps_is_compared_and_shown()
    {
        const string Block =
            "sql { SELECT $$;\nUPDATE main.sqlite_sequence SET seq = max(seq, 1) WHERE name = 'a' COLLATE NOCASE;$$ }";

        await using var database = await AppliedDatabase.CreateAsync();

        var applied = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(First, Block)
        );

        await Assert.That(applied.Refusal?.Message).IsNull();
        var before = await HistoryAsync(database);

        var report = await Recorder(database, Converted(First), Block.Replace("seq, 1", "seq, 2"))
            .MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains("max(seq, 1)");
        await Assert.That(report.Refusal.Message).Contains("max(seq, 2)");
        await Assert.That(await HistoryAsync(database)).IsEquivalentTo(before);
    }

    private static readonly string[] ThreeFiles =
    [
        "create module app; create entity Item { id: Int @primary; price: Int }",
        "module app\ncreate view Listed { from i in Item where i.price > 1 select { i.id } }",
        "create entity app.Region { id: Int @primary }",
    ];

    // As an older version would have written it: this one gives no such comment.
    private static async Task<AppliedDatabase> AppliedWithOtherSqlAsync(params string[] names)
    {
        var database = await AppliedDatabase.CreateAsync();

        var applied = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(ThreeFiles)
        );

        await Assert.That(applied.Refusal?.Message).IsNull();

        foreach (var name in names)
        {
            await ExecuteAsync(
                database,
                $"UPDATE goodb.migration_history SET sql = '/* older {name} */ ' || sql WHERE name = '{name}'"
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
        var before = await HistoryAsync(database);
        string[] converted = [.. ThreeFiles.Select(Converted)];

        var refused = await Recorder(database, converted).MarkConvertedAsync([]);

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(refused.Refusal!.Message).Contains("0002_m2 does not run what it ran");
        await Assert.That(refused.Refusal.Message).Contains("/* older m2 */ CREATE");

        await Assert
            .That(refused.Refusal.Message)
            .Contains("'goodb migration mark --converted --accept m2'");

        await Assert.That(await HistoryAsync(database)).IsEquivalentTo(before);

        var report = await Recorder(database, converted).MarkConvertedAsync(["m2"]);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).IsEquivalentTo(["0001_m1", "0002_m2", "0003_m3"]);
        var said = string.Join('\n', report.Notes);
        await Assert.That(said).Contains("/* older m2 */ CREATE");
        await Assert.That(said).Contains("'goodb migration status'");

        const string Sql = "SELECT name, sql FROM goodb.migration_history ORDER BY position";

        await Assert.That(await database.RowsAsync(Sql)).IsEquivalentTo(await fresh.RowsAsync(Sql));

        var after = await HistoryAsync(database);

        // The date and the command of the record stay.
        await Assert.That(after[1].Split("|CREATE")[0]).IsEqualTo(before[1].Split("|/*")[0]);

        string[] again = [.. converted.Select(x => "// again\n" + x)];
        var next = await Recorder(database, again).MarkConvertedAsync([]);

        await Assert.That(next.Refusal?.Message).IsNull();
        await Assert.That(next.Migrations).Count().IsEqualTo(3);

        var status = await new MigrationStatusReader(
            LanguageMigrations.Directory(again).Directory,
            PostgreSqlMigrationDatabase.Instance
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
        var before = await HistoryAsync(database);
        string[] converted = [.. ThreeFiles.Select(Converted)];

        var report = await Recorder(database, converted).MarkConvertedAsync(names.Split(','));

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains(said);
        await Assert.That(report.Refusal.Message).Contains("needs no acceptance");
        await Assert.That(await HistoryAsync(database)).IsEquivalentTo(before);
    }

    [Test]
    public async Task Both_kinds_of_acceptance_are_told_apart_and_are_in_one_command()
    {
        await using var database = await AppliedWithOtherSqlAsync("m2", "m3");

        await ExecuteAsync(
            database,
            "UPDATE goodb.migration_history SET how = 'marked', sql = '' WHERE name = 'm1'"
        );

        var before = await HistoryAsync(database);
        string[] converted = [.. ThreeFiles.Select(Converted)];
        var recorder = Recorder(database, converted);

        // What is accepted already is in the command too.
        foreach (var accepted in new string[][] { [], ["m2"], ["0003_m3", "m1"] })
        {
            var refused = await recorder.MarkConvertedAsync(accepted);

            await Assert
                .That(refused.Refusal!.Message)
                .Contains("'goodb migration mark --converted --accept m1,m2,m3'");

            await Assert.That(await HistoryAsync(database)).IsEquivalentTo(before);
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
                    "SELECT name FROM goodb.migration_history WHERE how = 'marked' AND sql = ''"
                )
            )
            .IsEquivalentTo(["m1"]);
    }
}
