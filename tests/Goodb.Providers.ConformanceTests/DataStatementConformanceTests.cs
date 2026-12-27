using System.Globalization;
using Goodb.Abstractions.Mapping;
using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Seeded;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The data statements of a migration (031): a query of the generated code finds the rows they write, and each column
/// holds what a mutation with the same literals stores in it.
/// </summary>
public sealed class DataStatementConformanceTests
{
    // Every column but the key, as each database writes the value that it holds.
    private static readonly string[] Columns =
    [
        "text",
        "letter",
        "tiny",
        "small",
        "number",
        "big",
        "single",
        "wide",
        "exact",
        "flag",
        "key",
        "at",
        "wall",
        "day",
        "hour",
        "document",
        "raw",
        "badge",
        "missing",
        "words",
        "counts",
        "prices",
        "instants",
        "walls",
        "days",
        "hours",
        "keys",
        "marks",
        "totals",
    ];

    // What each statement of 'SeededRows.Rows' affects, by its line.
    private static readonly string[] Affected =
    [
        "0002_m2.goml(3): 1",
        "0002_m2.goml(26): 1",
        "0002_m2.goml(40): 1",
        "0002_m2.goml(42): 1",
        "0002_m2.goml(44): 0",
        "0002_m2.goml(47): 1",
        "0002_m2.goml(49): 1",
    ];

    [Test]
    public async Task On_PostgreSql_a_migration_stores_what_a_mutation_stores()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory(SeededRows.Schema, SeededRows.Rows));

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(Told(report)).IsEqualTo(string.Join('\n', Affected));

        await ReadsAsync(GoodbPostgres.CreateSessionFactory(database.ConnectionString));

        var rows = await database.RowsAsync(
            "SELECT "
                + string.Join(", ", Columns.Select(x => $"quote_nullable(\"{x}\"::text)"))
                + " FROM seeded.sample ORDER BY id"
        );

        await Assert.That(rows.Count).IsEqualTo(2);
        await Assert.That(rows[1]).IsEqualTo(rows[0]);
    }

    [Test]
    public async Task On_SQLite_a_migration_stores_what_a_mutation_stores()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var report = await database.ApplyAsync(SeededRows.Schema, SeededRows.Rows);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(Told(report)).IsEqualTo(string.Join('\n', Affected));

        await ReadsAsync(GoodbSqlite.CreateSessionFactory(database.ConnectionString));

        var rows = await database.RowsAsync(
            "SELECT "
                + string.Join(", ", Columns.Select(x => $"quote(\"{x}\")"))
                + " FROM \"seeded.sample\" ORDER BY id"
        );

        await Assert.That(rows.Count).IsEqualTo(2);
        await Assert.That(rows[1]).IsEqualTo(rows[0]);
    }

    [Test]
    public async Task On_PostgreSql_the_script_writes_the_rows_that_apply_writes()
    {
        await using var applied = await AppliedDatabase.CreateAsync();
        await using var scripted = await AppliedDatabase.CreateAsync();
        var directory = Directory(SeededRows.Schema, SeededRows.Rows);

        await new MigrationApplier(applied.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            directory
        );

        var script = MigrationScript.Write(directory.Sequence, AppliedDatabase.ToolVersion);

        await scripted.RunWithPsqlAsync(script.Script!, stopsAtAnError: true);

        var query =
            "SELECT "
            + string.Join(", ", Columns.Select(x => $"quote_nullable(\"{x}\"::text)"))
            + " FROM seeded.sample";

        await Assert
            .That(string.Join('\n', await scripted.RowsAsync(query)))
            .IsEqualTo(string.Join('\n', await applied.RowsAsync(query)));
    }

    [Test]
    public async Task On_SQLite_the_script_writes_the_rows_that_apply_writes()
    {
        await using var applied = SqliteAppliedDatabase.Create();
        await using var scripted = SqliteAppliedDatabase.Create();

        await applied.AppliesAsync(Customers, CustomerRows);

        var script = MigrationScript.Write(
            SqliteDirectory(Customers, CustomerRows).Sequence,
            SqliteAppliedDatabase.ToolVersion,
            allowDestructive: true
        );

        await Assert.That(await scripted.RunScriptAsync(script.Script!)).IsEmpty();

        await Assert
            .That(string.Join('\n', await scripted.DataAsync("app.customer")))
            .IsEqualTo(string.Join('\n', await applied.DataAsync("app.customer")));
    }

    // 'mail' is written under the name it has at each line; the second file renames it, and then writes it.
    [Test]
    public async Task A_statement_over_a_member_that_a_later_line_renames_runs()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var report = await new MigrationApplier(
            postgres.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory(Customers, CustomerRows));

        await sqlite.AppliesAsync(Customers, CustomerRows);

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(
                string.Join(
                    ',',
                    await postgres.RowsAsync("SELECT id, email FROM app.customer ORDER BY id")
                )
            )
            .IsEqualTo("1|A@B,2|c@d");

        await Assert
            .That(
                string.Join(
                    ',',
                    await sqlite.RowsAsync("SELECT id, email FROM \"app.customer\" ORDER BY id")
                )
            )
            .IsEqualTo("1|A@B,2|c@d");
    }

    // 'null' as a branch of an assigned '? :' (052), beside values that PostgreSQL has to give a type.
    [Test]
    public async Task A_null_branch_is_written_by_a_data_statement()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var report = await new MigrationApplier(
            postgres.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory(Members, MemberRows));

        await sqlite.AppliesAsync(Members, MemberRows);

        await Assert.That(report.Refusal?.Message).IsNull();

        const string expected = "1|yes|yes,2|no|no";

        await Assert
            .That(string.Join(',', await postgres.RowsAsync(MissingOf("app.member"))))
            .IsEqualTo(expected);

        await Assert
            .That(string.Join(',', await sqlite.RowsAsync(MissingOf("\"app.member\""))))
            .IsEqualTo(expected);
    }

    [Test]
    public async Task On_PostgreSql_an_error_at_the_third_statement_leaves_nothing_of_the_file()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory(Customers, ThirdFails));

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(report.Refusal.Message).Contains("0002_m2.goml(5)");
        await Assert.That(report.Rows.Count).IsEqualTo(0);

        await Assert
            .That((await database.RowsAsync("SELECT count(*) FROM app.customer"))[0])
            .IsEqualTo("0");

        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(1);
    }

    [Test]
    public async Task On_SQLite_an_error_at_the_third_statement_leaves_nothing_of_the_file()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var report = await database.ApplyAsync(Customers, ThirdFails);

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(report.Refusal.Message).Contains("0002_m2.goml(5)");
        await Assert.That(report.Rows.Count).IsEqualTo(0);
        await Assert.That((await database.DataAsync("app.customer")).Count).IsEqualTo(0);
        await Assert.That((await database.RecordedSqlAsync()).Count).IsEqualTo(1);
    }

    // SQLite looks at the references before the commit, not at each statement.
    [Test]
    public async Task On_SQLite_a_row_without_the_row_it_refers_to_leaves_nothing_of_the_file()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var report = await database.ApplyAsync(
            Customers,
            """
            module app;

            insert Customer c { c.id = 1 c.mail = "a@b" }
            insert Note n { n.id = 1 n.of = 99 }
            """
        );

        await Assert.That(report.Refusal).IsNotNull();
        await Assert.That((await database.DataAsync("app.customer")).Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_baseline_says_that_the_data_statements_did_not_run()
    {
        var directory = Directory(Customers, CustomerRows);
        await using var created = await CreatedAsync(directory.InFileOrder.Replay.Final);
        await using var source = GoodbPostgres.CreateDataSource(created.ConnectionString);

        var report = await new MigrationRecorder(
            directory,
            source,
            AppliedDatabase.ToolVersion
        ).BaselineAsync(through: 2);

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(string.Join('\n', report.Notes))
            .Contains("The data statements of 0002_m2 did not run.");
    }

    [Test]
    public async Task A_sql_block_before_it_does_not_change_how_a_text_is_read()
    {
        await using var applied = await AppliedDatabase.CreateAsync();
        await using var scripted = await AppliedDatabase.CreateAsync();
        var directory = Directory(Customers, BackslashAfterSql);

        var report = await new MigrationApplier(
            applied.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(directory);

        var script = MigrationScript.Write(directory.Sequence, AppliedDatabase.ToolVersion);

        await scripted.RunWithPsqlAsync(script.Script!, stopsAtAnError: true);

        await Assert.That(report.Refusal?.Message).IsNull();

        foreach (var database in new[] { applied, scripted })
        {
            await Assert
                .That((await database.RowsAsync("SELECT mail FROM app.customer"))[0])
                .IsEqualTo("a\\nb");
        }
    }

    private const string BackslashAfterSql = """
        module app;

        postgres::sql { SET standard_conforming_strings = off }
        insert Customer c { c.id = 1 c.mail = "a\\nb" }
        """;

    private const string Members = """
        module app;

        create module app;

        create entity Member { id: Int @primary; joined: Date?; code: Uuid?; }
        """;

    private const string MemberRows = """
        module app;

        insert Member m { m.id = 1 }
        insert Member m { m.id = 2 m.joined = "2024-02-29" }
        update Member m where m.id > 0 set {
          m.joined = m.id == 1 ? "2024-03-01" : null
          m.code = m.id == 2 ? null : "abcdef01-2345-6789-abcd-ef0123456789"
        }
        """;

    private static string MissingOf(string table) =>
        "SELECT id, CASE WHEN joined IS NULL THEN 'no' ELSE 'yes' END, "
        + $"CASE WHEN code IS NULL THEN 'no' ELSE 'yes' END FROM {table} ORDER BY id";

    private const string Customers = """
        module app;

        create module app;

        create entity Customer { id: Int @primary; mail: String @unique; }

        create entity Note { id: Int @primary; of: Customer; }
        """;

    private const string CustomerRows = """
        module app;

        insert Customer c { c.id = 1 c.mail = "a@b" }
        alter entity Customer { rename mail to email; }
        update Customer c where c.email == "a@b" set { c.email = "A@B" }
        insert Customer c { c.id = 2 c.email = "c@d" }
        """;

    private const string ThirdFails = """
        module app;

        insert Customer c { c.id = 1 c.mail = "a" }
        insert Customer c { c.id = 2 c.mail = "b" }
        insert Customer c { c.id = 3 c.mail = "a" }
        """;

    private static string Told(ApplyReport report) =>
        string.Join(
            '\n',
            report.Rows.Select(x =>
                string.Create(CultureInfo.InvariantCulture, $"{x.Source}: {x.Count}")
            )
        );

    // The row 1 is of the generated mutations, the row 2 of the migration.
    private static async Task ReadsAsync(ISessionFactory factory)
    {
        await using var session = await factory.OpenSessionAsync();
        await session.WriteSample();
        await session.FillSampleFirst();
        await session.WriteStamp();

        var samples = await ListAsync(session.Samples());
        var wall = new DateTime(2024, 2, 29, 23, 59, 59, 500, DateTimeKind.Unspecified);

        var matching = await ListAsync(
            session.SampleMatching(
                samples[0].Text,
                '\'',
                255,
                short.MinValue,
                int.MinValue,
                long.MinValue,
                -0.1f,
                2d,
                -12345.600m,
                true,
                Guid.Parse("abcdef01-2345-6789-abcd-ef0123456789"),
                new DateTime(2024, 3, 1, 2, 59, 59, DateTimeKind.Utc).AddTicks(9_999_990),
                WallClockDateTime.From(wall).Value,
                new DateOnly(2024, 2, 29),
                new TimeOnly(10, 0, 0, 500).Add(TimeSpan.FromTicks(10)),
                "{\"a\": [1, \"it's\"]}",
                "gold"
            )
        );

        var holding = await ListAsync(
            session.SamplesHolding(
                "it's \"one\"",
                -5,
                1.50m,
                new DateTime(2024, 3, 1, 0, 0, 0, 500, DateTimeKind.Utc),
                new DateTime(2024, 3, 1),
                new DateOnly(2024, 12, 31),
                new TimeOnly(23, 59, 59, 999).Add(TimeSpan.FromTicks(9990)),
                Guid.Parse("fedcba98-7654-3210-fedc-ba9876543210"),
                "it's",
                -1
            )
        );

        var stamps = await ListAsync(session.Stamps());

        await Assert.That(samples[0].Text).Contains("of two lines");
        await Assert.That(string.Join(",", matching.Select(x => x.Id))).IsEqualTo("1,2");
        await Assert.That(string.Join(",", holding.Select(x => x.Id))).IsEqualTo("1,2");

        // The values that the schema fills in are filled in for a data statement too.
        await Assert
            .That(string.Join(",", stamps.Select(x => $"{x.Label}/{x.State}/{x.Version}")))
            .IsEqualTo($"by hand/new/{stamps[0].Version},by migration/new/{stamps[0].Version}");

        await Assert.That(stamps[1].Made.Year).IsGreaterThan(2025);
        await Assert.That(stamps[1].Said.Year).IsGreaterThan(2025);
    }

    private static async Task<List<T>> ListAsync<T>(IAsyncEnumerable<T> source)
    {
        var items = new List<T>();

        await foreach (var item in source)
        {
            items.Add(item);
        }

        return items;
    }
}
