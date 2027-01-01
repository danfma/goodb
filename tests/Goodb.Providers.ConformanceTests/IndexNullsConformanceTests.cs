using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Status;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.IndexNulls;
using Npgsql;
using Testcontainers.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 101: a <c>unique</c> whose nulls are the same, on both databases: what it refuses, what a migration makes and
/// changes, and what <c>adopt</c> and <c>status</c> take for it.
/// </summary>
public sealed class IndexNullsConformanceTests
{
    private const string Bare =
        "create module shop; create entity Sale { id: Int @primary; shop: Int; code: String? }";

    private const string Added =
        "alter entity Sale { add unique(shop, code, distinct_nulls: false) }";

    private const string Adopted =
        "alter entity Sale { adopt unique(shop, code, distinct_nulls: false, name: \"by_code\") }";

    private const string Priced =
        "create module shop; create function lower(value: String?): String? = \"lower\"; "
        + "create entity Sale { id: Int @primary; code: String?; price: Decimal? }";

    private const string OverPrice =
        "alter entity Sale { add unique(lower(code), price, distinct_nulls: false) }";

    private const string AdoptedOverPrice =
        "alter entity Sale { adopt unique(lower(code), price, distinct_nulls: false, name: \"by_code\") }";

    private const string PostgreSqlKeys =
        "SELECT pg_get_indexdef(i.indexrelid) FROM pg_index i WHERE i.indrelid = 'shop.sale'::regclass "
        + "AND NOT i.indisprimary ORDER BY 1";

    private const string SqliteKeys =
        "SELECT sql FROM sqlite_master WHERE type = 'index' AND tbl_name = 'shop.sale' AND sql IS NOT NULL ORDER BY name";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_second_null_is_refused_and_is_no_empty_text(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddTag(1, 1, null, null);
        await session.AddTag(2, 1, "", null);
        await session.AddTag(3, 1, "a", null);

        foreach (var code in new[] { null, "", "a" })
        {
            await Assert
                .That(async () => await session.AddTag(4, 1, code, null))
                .Throws<DbException>();
        }

        // 'else discard' meets it as any other unique key.
        await session.KeepTag(5, 1);

        // Of the rows that the condition takes: a zero is no null, and 1.0 is 1.00.
        await session.AddTag(6, 2, "a", null);
        await session.AddTag(7, 2, "b", 0m);
        await session.AddTag(8, 2, "c", 1.0m);

        foreach (var price in new decimal?[] { null, 0.0m, 1.00m })
        {
            await Assert
                .That(async () => await session.AddTag(9, 2, "z", price))
                .Throws<DbException>();
        }

        var kept = await session.Tags();

        await Assert.That(kept.Select(x => x.Id)).IsEquivalentTo([1, 2, 3, 6, 7, 8]);
    }

    [Test]
    public async Task A_migration_makes_changes_and_removes_it()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        string[] texts =
        [
            Bare,
            "alter entity Sale { add unique(shop, code) }",
            // One name, which a constraint had and an index takes.
            "alter entity Sale { remove unique(shop, code); add unique(shop, code, distinct_nulls: false) }",
            // The place that a member takes in the key of SQLite follows its '?'.
            "alter entity Sale { alter shop: Int? }",
            "alter entity Sale { rename code to label }",
        ];

        for (var count = 1; count <= texts.Length; count++)
        {
            await AppliesAsync(postgres, texts[..count]);
            await sqlite.AppliesAsync(texts[..count]);
        }

        await Assert
            .That((await postgres.RowsAsync(PostgreSqlKeys)).Single())
            .IsEqualTo(
                "CREATE UNIQUE INDEX sale_shop_label_key ON shop.sale USING btree (shop, label) NULLS NOT DISTINCT"
            );

        await Assert
            .That((await sqlite.RowsAsync(SqliteKeys)).Single())
            .Contains(
                "(ifnull(\"shop\", ''), \"shop\" IS NULL, ifnull(\"label\", ''), \"label\" IS NULL)"
            );

        await Assert
            .That((await IndexDrift.StatusAsync(postgres, texts)).Standing)
            .IsEqualTo(Standing.UpToDate);

        await Assert
            .That((await IndexDrift.StatusAsync(sqlite, texts)).Standing)
            .IsEqualTo(Standing.UpToDate);

        string[] removed =
        [
            .. texts,
            "alter entity Sale { remove index(name: \"sale_shop_label_key\"); add unique(shop, label) }",
        ];

        await AppliesAsync(postgres, removed);
        await sqlite.AppliesAsync(removed);

        await Assert
            .That((await postgres.RowsAsync(PostgreSqlKeys)).Single())
            .DoesNotContain("NULLS");

        await Assert.That(await sqlite.RowsAsync(SqliteKeys)).IsEmpty();
    }

    // In the key of SQLite a call takes two places, as a column does, and a Decimal says its collation again.
    [Test]
    public async Task Status_is_up_to_date_over_a_call_and_a_decimal()
    {
        string[] texts = [Priced, OverPrice];

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, texts);
        await sqlite.AppliesAsync(texts);

        await Assert
            .That((await sqlite.RowsAsync(SqliteKeys)).Single())
            .Contains("ifnull(\"price\", '0') COLLATE goodb_decimal, \"price\" IS NULL)");

        await Assert
            .That((await IndexDrift.StatusAsync(postgres, texts)).Standing)
            .IsEqualTo(Standing.UpToDate);

        await Assert
            .That((await IndexDrift.StatusAsync(sqlite, texts)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    [Test]
    [Arguments("ifnull(price, '0') COLLATE goodb_decimal", null)]
    [Arguments("ifnull(price, '0')", "COLLATE goodb_decimal")]
    public async Task Sqlite_adopts_it_over_a_decimal_with_its_collation_alone(
        string price,
        string? said
    )
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Priced);

        await database.ExecuteAsync(
            "CREATE UNIQUE INDEX by_code ON \"shop.sale\" "
                + $"(ifnull(lower(code), ''), lower(code) IS NULL, {price}, price IS NULL)"
        );

        var refusal = (await database.ApplyAsync(Priced, AdoptedOverPrice)).Refusal;

        if (said is null)
        {
            await Assert.That(refusal?.Message).IsNull();
        }
        else
        {
            await Assert.That(refusal?.Code).IsEqualTo("ORM575");
            await Assert.That(refusal?.Message).Contains(said);
        }
    }

    [Test]
    public async Task Rows_that_repeat_a_null_refuse_it_and_the_query_finds_them()
    {
        const string rows = " (id, shop, code) VALUES (1, 1, NULL), (2, 1, NULL)";

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, Bare);
        await sqlite.AppliesAsync(Bare);
        await postgres.ExecuteAsync("INSERT INTO shop.sale" + rows);
        await sqlite.ExecuteAsync("INSERT INTO \"shop.sale\"" + rows);

        var refused = (await ApplyAsync(postgres, Bare, Added)).Refusal?.Message ?? "";
        var sqliteRefused = (await sqlite.ApplyAsync(Bare, Added)).Refusal?.Message ?? "";

        await Assert.That(await postgres.RowsAsync(CountedBy(refused))).Count().IsEqualTo(1);
        await Assert.That(await sqlite.RowsAsync(CountedBy(sqliteRefused))).Count().IsEqualTo(1);
    }

    // The issue shows the constraint, and a database may have it: its index is the same, and goes with it.
    [Test]
    [Arguments("CREATE UNIQUE INDEX by_code ON shop.sale (shop, code) NULLS NOT DISTINCT", null)]
    [Arguments(
        "ALTER TABLE shop.sale ADD CONSTRAINT by_code UNIQUE NULLS NOT DISTINCT (shop, code)",
        null
    )]
    [Arguments(
        "CREATE UNIQUE INDEX by_code ON shop.sale (shop, code)",
        "it is not NULLS NOT DISTINCT, and the declared one is"
    )]
    [Arguments(
        "ALTER TABLE shop.sale ADD CONSTRAINT by_code UNIQUE NULLS NOT DISTINCT (shop, code) DEFERRABLE INITIALLY DEFERRED",
        "it is deferrable, and the declared one is not"
    )]
    [Arguments(
        "ALTER TABLE shop.sale ADD CONSTRAINT by_code UNIQUE NULLS NOT DISTINCT (shop, code) DEFERRABLE",
        "it is deferrable, and the declared one is not"
    )]
    public async Task PostgreSql_adopts_it_and_removes_what_it_adopted(string byHand, string? said)
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Bare);
        await database.ExecuteAsync(byHand);

        var refusal = (await ApplyAsync(database, Bare, Adopted)).Refusal;

        if (said is not null)
        {
            await Assert.That(refusal?.Code).IsEqualTo("ORM575");
            await Assert.That(refusal?.Message).Contains(said);

            return;
        }

        await Assert.That(refusal?.Message).IsNull();

        await AppliesAsync(
            database,
            Bare,
            Adopted,
            "alter entity Sale { remove index(name: \"by_code\") }"
        );

        await Assert.That(await database.RowsAsync(PostgreSqlKeys)).IsEmpty();
    }

    [Test]
    public async Task Status_tells_an_index_that_became_that_of_a_deferrable_constraint()
    {
        string[] texts =
        [
            Bare,
            "alter entity Sale { add unique(shop, code, distinct_nulls: false, name: \"by_code\") }",
        ];

        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, texts);

        await database.ExecuteAsync(
            "DROP INDEX shop.by_code; ALTER TABLE shop.sale "
                + "ADD CONSTRAINT by_code UNIQUE NULLS NOT DISTINCT (shop, code) DEFERRABLE"
        );

        var status = await IndexDrift.StatusAsync(database, texts);

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);

        await Assert
            .That(string.Join('\n', status.Divergences.Select(x => x.Message)))
            .Contains("it is deferrable, and the declared one is not");
    }

    [Test]
    [Arguments(
        "CREATE UNIQUE INDEX by_code ON \"shop.sale\" (shop, IFNULL(code, ''), (code IS NULL))",
        null
    )]
    [Arguments(
        "CREATE UNIQUE INDEX by_code ON \"shop.sale\" (shop, code)",
        "its key is (shop, code)"
    )]
    [Arguments(
        "CREATE UNIQUE INDEX by_code ON \"shop.sale\" (shop, ifnull(code, '-'), code IS NULL)",
        "'-'"
    )]
    public async Task Sqlite_adopts_it_and_no_other(string byHand, string? said)
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Bare);
        await database.ExecuteAsync(byHand);

        var refusal = (await database.ApplyAsync(Bare, Adopted)).Refusal?.Message;

        if (said is null)
        {
            await Assert.That(refusal).IsNull();
        }
        else
        {
            await Assert.That(refusal).Contains(said);
        }
    }

    // PostgreSQL keeps the names of indexes apart from those of checks and foreign keys.
    [Test]
    public async Task A_check_that_has_the_name_of_the_index_stays()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await AppliesAsync(
            database,
            Bare,
            "alter entity Sale { add unique(shop, code, distinct_nulls: false, name: \"by_code\"); add check(shop > 0, name: \"by_code\") }",
            "alter entity Sale { remove index(name: \"by_code\") }"
        );

        await Assert.That(await database.RowsAsync(PostgreSqlKeys)).IsEmpty();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT conname::text FROM pg_constraint WHERE conrelid = 'shop.sale'::regclass AND contype = 'c'"
                )
            )
            .IsEquivalentTo(["by_code"]);
    }

    // The guide says it: the word is new in PostgreSQL 15.
    [Test]
    public async Task PostgreSql_14_refuses_the_migration_and_keeps_nothing_of_it()
    {
        await using var container = new PostgreSqlBuilder("postgres:14-alpine").Build();
        await container.StartAsync();

        await using var source = GoodbPostgres.CreateDataSource(container.GetConnectionString());

        var report = await ApplyAsync(source, Bare + "; " + Added);

        await Assert.That(report.Refusal?.Message).Contains("NULLS");

        await using var connection = new NpgsqlConnection(container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT to_regclass('shop.sale') IS NULL";

        await Assert.That(await command.ExecuteScalarAsync() is true).IsTrue();
    }

    // The query that a refusal shows, which ends in ';'.
    private static string CountedBy(string message)
    {
        var start = message.IndexOf("SELECT ", StringComparison.Ordinal);
        var end = message.IndexOf(';', start);

        return "SELECT 'found' FROM (" + message[start..end] + ") AS repeated";
    }

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    ) => await ApplyAsync(database.DataSource, texts);

    private static async Task<ApplyReport> ApplyAsync(IDataSource source, params string[] texts) =>
        await new MigrationApplier(source, AppliedDatabase.ToolVersion).ApplyAsync(
            Directory(texts),
            allowDestructive: true
        );

    private static async Task AppliesAsync(AppliedDatabase database, params string[] texts) =>
        await Assert.That((await ApplyAsync(database, texts)).Refusal?.Message).IsNull();
}
