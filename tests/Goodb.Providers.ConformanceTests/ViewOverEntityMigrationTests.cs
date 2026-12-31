using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>308: an entity whose name a <c>view</c> of the project has now, by <c>create</c> and then by <c>apply</c>.</summary>
public sealed class ViewOverEntityMigrationTests : IDisposable
{
    private const string Sale = "module sales; entity Sale { id: Int @primary; amount: Int } ";

    private const string View =
        "view Revenue { from s in Sale select { s.id; total = s.amount } } ";

    private const string Members = "entity Revenue { id: Int @primary; total: Int } ";

    private const string PostgreSqlView =
        "CREATE VIEW sales.revenue WITH (security_invoker = true) AS SELECT s.id, s.amount AS total FROM sales.sale AS s";

    private const string SqliteView =
        "CREATE VIEW \"sales.revenue\" (\"id\", \"total\") AS SELECT \"s\".\"id\", \"s\".\"amount\" FROM \"sales.sale\" \"s\"";

    private readonly string _directory = System
        .IO.Directory.CreateTempSubdirectory("goodb-view-over-")
        .FullName;

    public void Dispose() => System.IO.Directory.Delete(_directory, recursive: true);

    [Test]
    public async Task An_external_entity_is_adopted_with_the_view_that_the_database_has()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        var tables = Create(Sale);
        await AppliesAsync(postgres, tables);
        await sqlite.AppliesAsync(tables);
        await postgres.ExecuteAsync("INSERT INTO sales.sale VALUES (1, 5); " + PostgreSqlView);
        await sqlite.ExecuteAsync("INSERT INTO \"sales.sale\" VALUES (1, 5); " + SqliteView);

        var external = Create(Sale + "external " + Members);
        var adopted = Create(Sale + View);

        await AppliesAsync(postgres, tables, external, adopted);
        await sqlite.AppliesAsync(tables, external, adopted);

        await Assert
            .That(await postgres.RowsAsync("SELECT id, total FROM sales.revenue"))
            .IsEquivalentTo(["1|5"]);

        await Assert
            .That(await sqlite.RowsAsync("SELECT id, total FROM \"sales.revenue\""))
            .IsEquivalentTo(["1|5"]);
    }

    // The second pair reads the other view, by a member that the external entity did not have.
    [Test]
    [Arguments("", "sales.sale AS s", "\"sales.sale\" \"s\"", "Sale")]
    [Arguments("; s.amount", "sales.customer AS s", "\"sales.customer\" \"s\"", "Customer")]
    public async Task Two_of_which_one_refers_to_the_other_are_adopted_in_one_file(
        string more,
        string postgresSource,
        string sqliteSource,
        string source
    )
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        var tables = Create(Sale);
        await AppliesAsync(postgres, tables);
        await sqlite.AppliesAsync(tables);

        await postgres.ExecuteAsync(
            "INSERT INTO sales.sale VALUES (1, 5); "
                + "CREATE VIEW sales.customer WITH (security_invoker = true) AS SELECT s.id"
                + (more.Length > 0 ? ", s.amount" : "")
                + " FROM sales.sale AS s; "
                + $"CREATE VIEW sales.invoice WITH (security_invoker = true) AS SELECT s.id, s.amount FROM {postgresSource}"
        );

        await sqlite.ExecuteAsync(
            "INSERT INTO \"sales.sale\" VALUES (1, 5); "
                + (
                    more.Length > 0
                        ? "CREATE VIEW \"sales.customer\" (\"id\", \"amount\") AS SELECT \"s\".\"id\", \"s\".\"amount\""
                        : "CREATE VIEW \"sales.customer\" (\"id\") AS SELECT \"s\".\"id\""
                )
                + " FROM \"sales.sale\" \"s\"; "
                + "CREATE VIEW \"sales.invoice\" (\"id\", \"amount\") AS SELECT \"s\".\"id\", \"s\".\"amount\" FROM "
                + sqliteSource
        );

        var external = Create(
            Sale
                + "external entity Customer { id: Int @primary } "
                + "external entity Invoice { id: Int @primary; amount: Int; customer: Customer by (id shared with id) }"
        );

        var adopted = Create(
            Sale
                + $"view Customer {{ from s in Sale select {{ s.id{more} }} }} view Invoice {{ from s in {source} select {{ s.id; s.amount }} }}"
        );

        await AppliesAsync(postgres, tables, external, adopted);
        await sqlite.AppliesAsync(tables, external, adopted);

        await Assert
            .That(await postgres.RowsAsync("SELECT id, amount FROM sales.invoice"))
            .IsEquivalentTo(["1|5"]);

        await Assert
            .That(await sqlite.RowsAsync("SELECT id, amount FROM \"sales.invoice\""))
            .IsEquivalentTo(["1|5"]);
    }

    // What the external entity named may be a table of somebody else, which no migration takes away.
    [Test]
    public async Task A_table_of_another_owner_stays_and_the_migration_is_refused()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        await postgres.ExecuteAsync(
            "CREATE SCHEMA sales; CREATE TABLE sales.revenue (id int PRIMARY KEY, total int NOT NULL); INSERT INTO sales.revenue VALUES (1, 5)"
        );

        await sqlite.ExecuteAsync(
            "CREATE TABLE \"sales.revenue\" (id INTEGER PRIMARY KEY, total INTEGER NOT NULL); INSERT INTO \"sales.revenue\" VALUES (1, 5)"
        );

        var texts = new[] { Create(Sale + "external " + Members), Create(Sale + View) };

        var ofPostgres = await ApplyAsync(postgres, texts);
        var ofSqlite = await sqlite.ApplyAsync(texts);

        await Assert.That(ofPostgres.Refusal?.Code).IsEqualTo("ORM691");
        await Assert.That(ofSqlite.Refusal?.Code).IsEqualTo("ORM691");

        await Assert
            .That(await postgres.RowsAsync("SELECT id, total FROM sales.revenue"))
            .IsEquivalentTo(["1|5"]);

        await Assert
            .That(await sqlite.RowsAsync("SELECT id, total FROM \"sales.revenue\""))
            .IsEquivalentTo(["1|5"]);
    }

    [Test]
    public async Task An_external_entity_of_another_name_and_what_referred_to_it_stay_beside_the_new_view()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        await postgres.ExecuteAsync(
            "CREATE SCHEMA sales; CREATE TABLE sales.old (id int PRIMARY KEY, total int NOT NULL); INSERT INTO sales.old VALUES (1, 5)"
        );

        await sqlite.ExecuteAsync(
            "CREATE TABLE \"old\" (id INTEGER PRIMARY KEY, total INTEGER NOT NULL); INSERT INTO \"old\" VALUES (1, 5)"
        );

        var texts = new[]
        {
            Create(
                Sale
                    + "@table(\"old\") external "
                    + Members
                    + "entity Note { id: Int @primary; of: Revenue }"
            ),
            Create(Sale + View),
        };

        await AppliesAsync(postgres, texts[0]);
        await sqlite.AppliesAsync(texts[0]);
        await postgres.ExecuteAsync("INSERT INTO sales.note VALUES (3, 1)");
        await sqlite.ExecuteAsync("INSERT INTO \"sales.note\" VALUES (3, 1)");
        await AppliesAsync(postgres, texts);
        await sqlite.AppliesAsync(texts);

        await Assert
            .That(
                await postgres.RowsAsync(
                    "SELECT (SELECT count(*) FROM sales.old), (SELECT count(*) FROM sales.revenue), (SELECT of_id FROM sales.note)"
                )
            )
            .IsEquivalentTo(["1|0|1"]);

        await Assert
            .That(
                await sqlite.RowsAsync(
                    "SELECT (SELECT count(*) FROM \"old\"), (SELECT count(*) FROM \"sales.revenue\"), (SELECT of_id FROM \"sales.note\")"
                )
            )
            .IsEquivalentTo(["1|0|1"]);
    }

    // The table is there until the person who has the rows writes its 'drop', live or kept.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_table_of_the_project_goes_by_the_word_of_a_person_alone(bool isKeptBefore)
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        var texts = new List<string> { Create(Sale + Members) };

        if (isKeptBefore)
        {
            texts.Add(Create(Sale));
        }

        await AppliesAsync(postgres, [.. texts]);
        await sqlite.AppliesAsync([.. texts]);
        await postgres.ExecuteAsync("INSERT INTO sales.revenue VALUES (7, 9)");
        await sqlite.ExecuteAsync("INSERT INTO \"sales.revenue\" VALUES (7, 9)");

        var asked = Create(Sale + View);

        await Assert.That(asked).Contains("write 'drop entity Revenue'");

        foreach (
            var refused in new[]
            {
                await ApplyAsync(postgres, [.. texts, asked]),
                await sqlite.ApplyAsync([.. texts, asked]),
            }
        )
        {
            await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM237");
        }

        await Assert
            .That(await postgres.RowsAsync("SELECT id, total FROM sales.revenue"))
            .IsEquivalentTo(["7|9"]);

        const string decided =
            "module sales; "
            + "postgres::sql { INSERT INTO sales.sale (id, amount) SELECT id, total FROM sales.revenue; }; "
            + "sqlite::sql { INSERT INTO \"sales.sale\" (id, amount) SELECT id, total FROM \"sales.revenue\"; }; "
            + "drop entity Revenue; create "
            + View;

        texts.Add(decided);
        await AppliesAsync(postgres, [.. texts]);
        await sqlite.AppliesAsync([.. texts]);

        await Assert
            .That(await postgres.RowsAsync("SELECT id, total FROM sales.revenue"))
            .IsEquivalentTo(["7|9"]);

        await Assert
            .That(await sqlite.RowsAsync("SELECT id, total FROM \"sales.revenue\""))
            .IsEquivalentTo(["7|9"]);
    }

    private string Create(string schema)
    {
        var result = new MigrationAuthor(new AuthoredDirectory(_directory)).Create(
            new MigrationRequest([new SchemaSource("sales.goql", schema, "snake_case")])
        );

        return result.Written is { } written
            ? File.ReadAllText(written)
            : throw new InvalidOperationException(
                string.Join(" ", result.Diagnostics.Select(x => x.Message))
            );
    }

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            Directory(texts),
            allowDestructive: true
        );

    private static async Task AppliesAsync(AppliedDatabase database, params string[] texts)
    {
        var report = await ApplyAsync(database, texts);

        await Assert.That(report.Refusal?.Message).IsNull();
    }
}
