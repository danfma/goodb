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

    private static MigrationRecorder Recorder(AppliedDatabase database, params string[] texts) =>
        new(LanguageMigrations.Directory(texts), database.DataSource, "2");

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

        var recorder = new MigrationRecorder(
            LanguageMigrations.Directory(Converted(First), Converted(Second)),
            database.DataSource,
            "2",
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
}
