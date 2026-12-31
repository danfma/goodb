using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>099, "status" and "baseline": a view that a database lacks, or has otherwise (<c>ORM691</c>).</summary>
public sealed class ViewDriftConformanceTests
{
    private const string Tables = """
        create module app
        create entity Sale { id: Int @primary; amount: Int; price: Decimal; status: String }
        """;

    private const string Views = """
        module app
        create view PaidSale { from s in Sale where s.status == "paid" select { s.id; s.amount } }
        create view BigSale { from p in PaidSale where p.amount > 10 select { p.id } }
        create view Turnover { from s in Sale group s by s.status into g select { g.status; total = sum(from s in g select s.price) } }
        """;

    // A type that changes under the views, which are then made again.
    private const string Longer = "alter entity app.Sale { alter amount: Long }";

    private static readonly (string, string)[] Files =
    [
        ("tables", Tables),
        ("views", Views),
        ("longer", Longer),
    ];

    [Test]
    public async Task What_apply_made_has_nothing_to_say()
    {
        var postgres = await PostgreSqlStatusAsync("SELECT 1");
        var sqlite = await SqliteStatusAsync("SELECT 1");

        await Assert.That(postgres.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(postgres.Warnings).IsEmpty();
        await Assert.That(sqlite.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(sqlite.Warnings).IsEmpty();
    }

    [Test]
    [Arguments(
        "DROP VIEW app.big_sale",
        "\"app\".\"big_sale\" is not there, which 0002_views made"
    )]
    [Arguments(
        "DROP VIEW app.big_sale; CREATE TABLE app.big_sale (id int)",
        "\"app\".\"big_sale\" is a table"
    )]
    [Arguments(
        "DROP VIEW app.big_sale; CREATE VIEW app.big_sale WITH (security_invoker = true) AS SELECT 1 AS other",
        "lacks the columns \"id\""
    )]
    [Arguments(
        "ALTER VIEW app.big_sale RESET (security_invoker)",
        "ALTER VIEW \"app\".\"big_sale\" SET (security_invoker = true)"
    )]
    public async Task A_view_of_PostgreSql_that_is_not_what_was_made_is_told(
        string sql,
        string expected
    )
    {
        var status = await PostgreSqlStatusAsync(sql);

        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM691"]);
        await Assert.That(status.Divergences[0].Message).Contains(expected);
        await Assert.That(status.Divergences[0].Message).DoesNotContain("paid_sale");
    }

    [Test]
    [Arguments("DROP VIEW \"app.big_sale\"", "is not there, which 0002_views made")]
    [Arguments("DROP VIEW \"app.big_sale\"; CREATE TABLE \"app.big_sale\" (id int)", "is a table")]
    public async Task A_view_of_SQLite_that_is_not_what_was_made_is_told(
        string sql,
        string expected
    )
    {
        var status = await SqliteStatusAsync(sql);

        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM691"]);
        await Assert.That(status.Divergences[0].Message).Contains(expected);
    }

    [Test]
    public async Task Another_query_is_a_warning()
    {
        var postgres = await PostgreSqlStatusAsync(
            "CREATE OR REPLACE VIEW app.big_sale WITH (security_invoker = true) AS SELECT id FROM app.sale"
        );

        var sqlite = await SqliteStatusAsync(
            "DROP VIEW \"app.big_sale\"; CREATE VIEW \"app.big_sale\" (id) AS SELECT id FROM \"app.sale\""
        );

        foreach (var status in new[] { postgres, sqlite })
        {
            await Assert.That(status.Divergences).IsEmpty();
            await Assert.That(status.Warnings.Count).IsEqualTo(1);
            await Assert.That(status.Warnings[0]).Contains("big_sale");
            await Assert.That(status.Warnings[0]).Contains("another query");
        }
    }

    [Test]
    public async Task A_baseline_records_nothing_while_a_view_is_missing()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var directory = Directory(Files);
        await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);
        await database.ExecuteAsync("DROP TABLE goodb.migration_history; DROP VIEW app.big_sale");
        var recorder = new MigrationRecorder(directory, database.DataSource, "1");

        var refused = await recorder.BaselineAsync(through: 3);

        await Assert.That(refused.Refusal?.Message).Contains("view \"app\".\"big_sale\"");

        await database.ExecuteAsync(
            "CREATE VIEW app.big_sale (id) WITH (security_invoker = true) AS SELECT id FROM app.paid_sale WHERE amount > 10"
        );

        var report = await recorder.BaselineAsync(through: 3);

        await Assert.That(report.Refusal?.Message).IsNull();
        // The amount is a Long, and the 10 of a hand is an integer: that is more than another alias.
        await Assert.That(report.Notes.Single(x => x.Contains("view"))).Contains("another query");
    }

    [Test]
    public async Task The_query_of_the_migrations_under_other_aliases_is_no_warning()
    {
        var status = await PostgreSqlStatusAsync(
            "CREATE OR REPLACE VIEW app.big_sale WITH (security_invoker = true) AS SELECT id FROM app.paid_sale WHERE amount > '10'::bigint"
        );

        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Warnings).IsEmpty();
    }

    private static async Task<MigrationStatus> PostgreSqlStatusAsync(string sql)
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var directory = Directory(Files);
        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes).IsEmpty();
        await database.ExecuteAsync(sql);

        return await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, null);
    }

    private static async Task<MigrationStatus> SqliteStatusAsync(string sql)
    {
        await using var database = SqliteAppliedDatabase.Create();
        var directory = SqliteDirectory(Files);

        await Assert.That((await database.ApplyAsync(directory)).Refusal?.Message).IsNull();
        await database.ExecuteAsync(sql);

        return await new MigrationStatusReader(
            directory.Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);
    }
}
