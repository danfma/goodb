using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>048 on SQLite: the tables of collections through migrations, rebuilds included, over rows that stay.</summary>
public sealed class SqliteCollectionTableMigrationTests
{
    private const string Shop = """
        create module shop
        create entity Product {
          id: Int @primary
          titles: Map<String, String>(table: "product_titles")
          marks: List<Int>(table: "product_marks")
          places: Set<String>(table: "product_places")
        }
        """;

    private const string Rows = """
        INSERT INTO "shop.product" (id) VALUES (1), (2);
        INSERT INTO product_titles (product_id, key, value) VALUES (1, 'en', 'a'), (2, 'pt', 'b');
        INSERT INTO product_marks (product_id, position, value) VALUES (1, 0, 7);
        INSERT INTO product_places (product_id, value) VALUES (1, 'x');
        """;

    private static readonly string[] Changes =
    [
        """
            alter entity Product {
              alter titles: Map<String, String>(table: "titles", owner: "prod", key: "locale", value: "text")
              alter marks: List<Long>(table: "product_marks", index: "seq")
              rename places to sites
            }
            """,
        "rename entity shop.Product to shop.Article",
    ];

    // #417: the file of PostgreSQL runs here too, and the table is the one it was.
    [Test]
    public async Task A_collection_becomes_an_entity_over_its_table()
    {
        await using var database = SqliteAppliedDatabase.Create();
        const string owner = CollectionTableMigrationConformanceTests.PolicedOwner;
        const string entity = CollectionTableMigrationConformanceTests.CollectionAsEntity;
        await database.ApplyAsync(owner);

        await database.ExecuteAsync(
            """
            INSERT INTO "app.customer" (tenant_id, id) VALUES
              ('11111111-1111-1111-1111-111111111111', 1), ('22222222-2222-2222-2222-222222222222', 1);
            INSERT INTO customer_addresses (customer_tenant_id, customer_id, position, street) VALUES
              ('11111111-1111-1111-1111-111111111111', 1, 0, 's'), ('22222222-2222-2222-2222-222222222222', 1, 0, 'u');
            """
        );

        var directory = LanguageMigrations.SqliteDirectory(owner, entity);

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            directory,
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT customer_id, position, street FROM customer_addresses ORDER BY street"
                )
            )
            .IsEquivalentTo(["1|0|s", "1|0|u"]);

        var status = await new MigrationStatusReader(
            directory.Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);

        await database.ExecuteAsync(
            "PRAGMA foreign_keys = ON; DELETE FROM \"app.customer\" WHERE tenant_id LIKE '1%';"
        );

        await Assert
            .That(await database.RowsAsync("SELECT street FROM customer_addresses"))
            .IsEquivalentTo(["u"]);
    }

    [Test]
    public async Task Changed_names_and_a_renamed_owner_keep_the_rows()
    {
        await using var database = await WithRowsAsync();

        await database.AppliesAsync([Shop, .. Changes]);

        await Assert.That(await database.DifferenceAsync([Shop, .. Changes])).IsEmpty();

        await Assert
            .That(await database.RowsAsync("SELECT prod, locale, text FROM titles ORDER BY 1"))
            .IsEquivalentTo(["1|en|a", "2|pt|b"]);

        await Assert
            .That(await database.RowsAsync("SELECT article_id, seq, value FROM product_marks"))
            .IsEquivalentTo(["1|0|7"]);

        await Assert
            .That(await database.RowsAsync("SELECT count(*) FROM pragma_foreign_key_check"))
            .IsEquivalentTo(["0"]);
    }

    [Test]
    public async Task The_cascade_is_there_after_the_owner_is_rebuilt()
    {
        const string Change =
            "alter entity Product { add level: Int @default(1) @check(level > 0) }";
        await using var database = await WithRowsAsync();

        await database.AppliesAsync(Shop, Change);
        await database.ExecuteAsync("DELETE FROM \"shop.product\" WHERE id = 1");

        await Assert.That(await database.DifferenceAsync(Shop, Change)).IsEmpty();

        await Assert
            .That(await database.RowsAsync("SELECT product_id FROM product_titles"))
            .IsEquivalentTo(["2"]);
    }

    [Test]
    public async Task A_dropped_collection_takes_its_table_and_only_as_asked()
    {
        const string Change = "alter entity Product { drop titles }";
        await using var database = await WithRowsAsync();

        var refused = await new MigrationApplier(
            database.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).ApplyAsync(LanguageMigrations.SqliteDirectory(Shop, Change), allowDestructive: false);

        await Assert.That(refused.Refusal?.Message).Contains("product_titles");
    }

    [Test]
    public async Task The_tables_go_with_a_dropped_owner()
    {
        await using var database = await WithRowsAsync();
        var directory = LanguageMigrations.SqliteDirectory(Shop, "drop entity shop.Product");

        var report = await database.ApplyAsync(directory);

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE 'product%'"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task The_table_of_a_collection_is_rebuilt_with_its_rows_and_its_cascade()
    {
        const string Before = """
            create module shop
            create entity Customer {
              id: Int @primary
              a: List<record { street: String; number: Int }>(table: "addresses")
            }
            """;

        const string Change =
            "alter entity Customer { alter a: List<record { street: String; number: Decimal }>(table: \"addresses\") }";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Before);

        await database.ExecuteAsync(
            "INSERT INTO \"shop.customer\" (id) VALUES (1), (2); "
                + "INSERT INTO addresses (customer_id, position, street, number) VALUES (1, 0, 's', 2), (2, 0, 't', 3);"
        );

        await database.AppliesAsync(Before, Change);
        await Assert.That((await database.RecordedSqlAsync())[^1]).Contains("goodb_rebuild");
        await database.ExecuteAsync("DELETE FROM \"shop.customer\" WHERE id = 1");

        await Assert.That(await database.DifferenceAsync(Before, Change)).IsEmpty();

        await Assert
            .That(await database.RowsAsync("SELECT customer_id, street, number FROM addresses"))
            .IsEquivalentTo(["2|t|3"]);
    }

    [Test]
    public async Task A_baseline_tells_of_a_foreign_key_that_does_not_cascade()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            "CREATE TABLE \"shop.product\" (id INTEGER NOT NULL PRIMARY KEY); "
                + "CREATE TABLE product_places (product_id INTEGER NOT NULL REFERENCES \"shop.product\" (id), "
                + "value TEXT NOT NULL, PRIMARY KEY (product_id, value));"
        );

        var recorder = new MigrationRecorder(
            LanguageMigrations.SqliteDirectory(
                """
                create module shop
                create entity Product { id: Int @primary; places: Set<String>(table: "product_places") }
                """
            ),
            database.DataSource,
            SqliteAppliedDatabase.ToolVersion
        );

        var report = await recorder.BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(string.Join('\n', report.Notes)).Contains("product_places");
    }

    [Test]
    public async Task A_baseline_names_a_missing_column_of_a_collection()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            "CREATE TABLE \"shop.product\" (id INTEGER NOT NULL PRIMARY KEY); "
                + "CREATE TABLE product_places (product_id INTEGER NOT NULL, label TEXT NOT NULL);"
        );

        var recorder = new MigrationRecorder(
            LanguageMigrations.SqliteDirectory(
                """
                create module shop
                create entity Product { id: Int @primary; places: Set<String>(table: "product_places") }
                """
            ),
            database.DataSource,
            SqliteAppliedDatabase.ToolVersion
        );

        var report = await recorder.BaselineAsync();

        await Assert.That(report.Refusal?.Message).Contains("column \"value\"");
    }

    // 061: checks written in SQL, one of them of SQLite alone, go with the owner through the rebuild of its table,
    // and the items of its collections stay.
    [Test]
    public async Task An_owner_with_checks_in_SQL_is_rebuilt_and_its_items_stay()
    {
        const string Before = """
            create module shop
            create
            entity Crate { id: Int @primary; name: String; count: Int @default(1); tags: Set<String>(table: "crate_tags"); rules { check("length(name) > 0", language: "sql", name: "crate_named"); sqlite::check("name NOT GLOB '*[0-9]*'", language: "sql", name: "crate_without_digits") } }
            """;

        const string Change = "alter entity Crate { alter count: Decimal @default(1) }";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Before);

        await database.ExecuteAsync(
            "INSERT INTO \"shop.crate\" (id, name) VALUES (1, 'a'), (2, 'b'); "
                + "INSERT INTO crate_tags (crate_id, value) VALUES (1, 'x'), (2, 'y');"
        );

        await database.AppliesAsync(Before, Change);

        await Assert.That((await database.RecordedSqlAsync())[^1]).Contains("goodb_rebuild");
        await Assert.That(await database.DifferenceAsync(Before, Change)).IsEmpty();

        await Assert
            .That(await database.RowsAsync("SELECT crate_id, value FROM crate_tags ORDER BY 1"))
            .IsEquivalentTo(["1|x", "2|y"]);

        foreach (var refused in new[] { "''", "'a1'" })
        {
            await Assert
                .That(async () =>
                    await database.ExecuteAsync(
                        $"UPDATE \"shop.crate\" SET name = {refused} WHERE id = 1"
                    )
                )
                .Throws<SqliteException>();
        }

        await database.ExecuteAsync("DELETE FROM \"shop.crate\" WHERE id = 1");

        await Assert
            .That(await database.RowsAsync("SELECT crate_id, value FROM crate_tags"))
            .IsEquivalentTo(["2|y"]);
    }

    private static async Task<SqliteAppliedDatabase> WithRowsAsync()
    {
        var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Shop);
        await database.ExecuteAsync(Rows);

        return database;
    }
}
