using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A view that was made before a query in a fitted value was kept from being copied (#369), or before the one of an average
/// was written once (#384): the database keeps the one that it has, and nothing stops for it.
/// </summary>
public sealed class ViewReadOnceMigrationTests : IDisposable
{
    private const string Schema = """
        module app

        entity Customer { id: Int @primary }

        entity Sale { id: Int @primary; customer: Int; price: Decimal }

        view Due {
          from c in Customer
          select { c.id; total = sum(from s in Sale where s.customer == c.id select s.price) }
        }
        """;

    private const string AverageSchema = """
        module app

        entity Customer { id: Int @primary }

        entity Sale { id: Int @primary; customer: Int; price: Decimal }

        view Crowd {
          from c in Customer
          select { c.id; mean = average(from s in Sale where s.customer == c.id select count(from t in Sale where t.price > s.price)) }
        }
        """;

    private readonly string _directory = System
        .IO.Directory.CreateTempSubdirectory("goodb-view-once-")
        .FullName;

    public void Dispose() => System.IO.Directory.Delete(_directory, recursive: true);

    [Test]
    public async Task A_view_that_was_made_before_stays_until_it_is_made_again()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var made = Create(Schema)!;
        await AppliesAsync(database, made);
        await MakeAsBeforeAsync(database);

        // 'create' compares the files with the project, so it has nothing to write.
        await Assert.That(Create(Schema)).IsNull();

        var again = await AppliesAsync(database, made);
        await Assert.That(again.Notes).IsEmpty();

        // A later migration is applied, and leaves the view.
        var later = Create(Schema + " entity Region { id: Int @primary }")!;
        await Assert.That(later).DoesNotContain("view");
        var after = await AppliesAsync(database, made, later);
        await Assert.That(after.Notes).IsEmpty();

        var status = await new MigrationStatusReader(
            Directory(made, later).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, null);

        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Warnings.Single()).Contains("another query");
    }

    // The history keeps the SQL that ran, which is no longer that of the file.
    [Test]
    public async Task A_converted_file_with_such_a_view_is_not_recorded_again()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var made = Create(Schema)!;
        await AppliesAsync(database, made);

        await database.ExecuteAsync(
            "UPDATE goodb.migration_history SET sql = replace(sql, ' OFFSET 0)', ')')"
        );

        var report = await new ConvertedMigrationRecorder(
            Directory(made + "\n"),
            database.DataSource
        ).MarkConvertedAsync([]);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
    }

    // The history is lost, and the view is the one of an older version: it is recorded, and told.
    [Test]
    public async Task A_baseline_records_a_view_that_was_made_before_and_warns_of_it()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var made = Create(Schema)!;
        await AppliesAsync(database, made);
        await MakeAsBeforeAsync(database);

        await BaselineWarnsAsync(database, made, "due");
    }

    [Test]
    public async Task A_baseline_records_a_view_of_an_average_that_was_made_before_and_warns_of_it()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var made = Create(AverageSchema)!;
        await AppliesAsync(database, made);

        const string greater =
            "(SELECT CAST(count(*) AS integer) FROM app.sale t WHERE t.price > s.price)";

        await database.ExecuteAsync(
            "CREATE OR REPLACE VIEW app.crowd WITH (security_invoker = true) AS SELECT c.id, "
                + $"(SELECT CAST(sum({greater}) AS double precision) / count({greater}) FROM app.sale s WHERE s.customer = c.id) AS mean "
                + "FROM app.customer c"
        );

        await BaselineWarnsAsync(database, made, "crowd");
    }

    [Test]
    public async Task A_baseline_of_SQLite_records_a_view_of_an_average_that_was_made_before_and_warns_of_it()
    {
        await using var database = SqliteAppliedDatabase.Create();
        var directory = SqliteDirectory(Create(AverageSchema)!);
        await Assert.That((await database.ApplyAsync(directory)).Refusal?.Message).IsNull();

        const string greater = "(SELECT count(*) FROM \"app.sale\" t WHERE t.price > s.price)";

        await database.ExecuteAsync(
            "DROP TABLE goodb_migration_history; DROP VIEW \"app.crowd\"; CREATE VIEW \"app.crowd\" (id, mean) AS SELECT c.id, "
                + $"(SELECT CAST(sum({greater}) AS REAL) / count({greater}) FROM \"app.sale\" s WHERE s.customer = c.id) "
                + "FROM \"app.customer\" c"
        );

        var report = await new MigrationRecorder(
            directory,
            database.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes.Single()).Contains("crowd");
        await Assert.That(report.Notes.Single()).Contains("another query");
    }

    private static async Task BaselineWarnsAsync(AppliedDatabase database, string made, string view)
    {
        await database.ExecuteAsync("DROP TABLE goodb.migration_history");

        var report = await new MigrationRecorder(
            Directory(made),
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations.Count).IsEqualTo(1);
        await Assert.That(report.Notes.Single()).Contains(view);
        await Assert.That(report.Notes.Single()).Contains("another query");
    }

    private static async Task MakeAsBeforeAsync(AppliedDatabase database)
    {
        var query = (
            await database.RowsAsync("SELECT pg_get_viewdef('app.due'::regclass)")
        ).Single();

        var before = query.Replace("OFFSET 0", string.Empty, StringComparison.Ordinal);

        await Assert.That(before).IsNotEqualTo(query);

        await database.ExecuteAsync(
            $"CREATE OR REPLACE VIEW app.due WITH (security_invoker = true) AS {before}"
        );
    }

    // The text of the migration that 'create' writes, or null when there is nothing to write.
    private string? Create(string schema)
    {
        var result = new MigrationAuthor(new AuthoredDirectory(_directory)).Create(
            new MigrationRequest([new SchemaSource("app.goql", schema, "snake_case")])
        );

        return result.Written is { } written ? File.ReadAllText(written) : null;
    }

    private static async Task<ApplyReport> AppliesAsync(
        AppliedDatabase database,
        params string[] texts
    )
    {
        var report = await new MigrationApplier(
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory(texts));

        await Assert.That(report.Refusal?.Message).IsNull();

        return report;
    }
}
