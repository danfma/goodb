using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031, "SQLite": the changes that an <c>ALTER TABLE</c> makes in place, on a database with rows. The rows keep their
/// values, and the schema is that of the files.
/// </summary>
public sealed class SqliteInPlaceMigrationTests
{
    private const string Shop = """
        create module shop;
        create entity Customer {
          id: Int @primary;
          mail: String @unique;
          notes: String? @max_length(20);
          fax: String?;
        }
        create entity Order {
          id: Int @primary;
          customer: Customer;
          total: Int @min(0);
        }
        """;

    private const string Rows = """
        INSERT INTO "shop.customer" (id, mail, notes, fax) VALUES (1, 'a@x', 'n1', 'f1'), (2, 'b@x', NULL, NULL);
        INSERT INTO "shop.order" (id, customer_id, total) VALUES (10, 1, 5), (11, 2, 7);
        """;

    private static async Task<SqliteAppliedDatabase> WithRowsAsync()
    {
        var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Shop);
        await database.ExecuteAsync(Rows);

        return database;
    }

    // The history keeps what ran, which tells a rebuild from a change in place.
    private static async Task<string> RanAsync(SqliteAppliedDatabase database) =>
        (await database.RecordedSqlAsync())[^1];

    [Test]
    public async Task Members_are_added_in_place_and_the_rows_stay()
    {
        const string Change = """
            alter entity Customer {
              add phone: String = "0";
              add code: Int? = 4;
              add active: Bool?;
              add level: Int @default(1);
              add friend: Customer?;
              add tags: Set<String>;
            }
            """;

        await using var database = await WithRowsAsync();

        await database.AppliesAsync(Shop, Change);

        await Assert.That(await RanAsync(database)).DoesNotContain("goodb_rebuild");

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, mail, phone, code, active, level, friend_id, tags FROM \"shop.customer\" ORDER BY id"
                )
            )
            .IsEquivalentTo(["1|a@x|0|4|NULL|1|NULL|[]", "2|b@x|0|4|NULL|1|NULL|[]"]);

        await Assert.That(await database.DifferenceAsync(Shop, Change)).IsEmpty();
    }

    [Test]
    public async Task A_rename_of_an_entity_and_members_is_made_in_place()
    {
        const string Change = """
            alter entity Customer { rename mail to email; rename notes to remark; }
            rename entity Customer to Client;
            alter entity Order { rename customer to client; }
            """;

        await using var database = await WithRowsAsync();
        var orders = await database.RowsAsync("SELECT id, customer_id, total FROM \"shop.order\"");

        await database.AppliesAsync(Shop, Change);

        await Assert.That(await RanAsync(database)).DoesNotContain("goodb_rebuild");

        await Assert
            .That(await database.RowsAsync("SELECT id, client_id, total FROM \"shop.order\""))
            .IsEquivalentTo(orders);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, email, remark, fax FROM \"shop.client\" ORDER BY id"
                )
            )
            .IsEquivalentTo(["1|a@x|n1|f1", "2|b@x|NULL|NULL"]);
    }

    [Test]
    public async Task Not_null_and_checks_are_set_and_dropped_in_place()
    {
        const string Change = """
            alter entity Customer { alter notes: String = "none"; alter fax: String? @max_length(40); }
            alter entity Order { alter total: Int?; add @check(total < 100, name: "cap"); }
            """;

        await using var database = await WithRowsAsync();

        await database.AppliesAsync(Shop, Change);

        await Assert.That(await RanAsync(database)).DoesNotContain("goodb_rebuild");

        await Assert
            .That(await database.RowsAsync("SELECT notes, fax FROM \"shop.customer\" ORDER BY id"))
            .IsEquivalentTo(["n1|f1", "none|NULL"]);

        await Assert.That(await database.DifferenceAsync(Shop, Change)).IsEmpty();
    }

    // SQLite documents DROP CONSTRAINT for NOT NULL and check alone (031, "SQLite"). This pins what it does with a
    // foreign key, inside a transaction with foreign keys on: it removes it, and a rollback brings it back.
    [Test]
    public async Task Sqlite_drops_a_named_foreign_key_and_rolls_it_back()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            """
            CREATE TABLE a (id INTEGER PRIMARY KEY);
            CREATE TABLE b (id INTEGER PRIMARY KEY, a INTEGER, CONSTRAINT fk FOREIGN KEY (a) REFERENCES a (id));
            """
        );

        const string Keys = "SELECT count(*) FROM pragma_foreign_key_list('b')";

        await database.ExecuteAsync(
            "PRAGMA foreign_keys = ON; BEGIN; ALTER TABLE b DROP CONSTRAINT fk; ROLLBACK"
        );

        await Assert.That(await database.RowsAsync(Keys)).IsEquivalentTo(["1"]);

        await database.ExecuteAsync(
            "PRAGMA foreign_keys = ON; BEGIN; ALTER TABLE b DROP CONSTRAINT fk; COMMIT"
        );

        await Assert.That(await database.RowsAsync(Keys)).IsEquivalentTo(["0"]);
    }

    [Test]
    public async Task A_dropped_reference_loses_its_foreign_key_and_column_in_place()
    {
        const string Change = "alter entity Order { drop customer; }";

        await using var database = await WithRowsAsync();

        await database.AppliesAsync(Shop, Change);

        await Assert.That(await RanAsync(database)).Contains("DROP CONSTRAINT");
        await Assert.That(await RanAsync(database)).DoesNotContain("goodb_rebuild");

        await Assert
            .That(await database.RowsAsync("SELECT id, total FROM \"shop.order\" ORDER BY id"))
            .IsEquivalentTo(["10|5", "11|7"]);

        await Assert.That(await database.DifferenceAsync(Shop, Change)).IsEmpty();
    }

    [Test]
    public async Task A_kept_reference_removes_its_foreign_key_in_place()
    {
        await using var database = await WithRowsAsync();

        await database.AppliesAsync(Shop, "alter entity Order { keep customer; }");

        await Assert.That(await RanAsync(database)).DoesNotContain("goodb_rebuild");

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT count(*) FROM pragma_foreign_key_list('shop.order')"
                )
            )
            .IsEquivalentTo(["0"]);

        await Assert
            .That(
                await database.RowsAsync("SELECT id, customer_id FROM \"shop.order\" ORDER BY id")
            )
            .IsEquivalentTo(["10|1", "11|2"]);
    }

    [Test]
    public async Task A_member_with_the_default_of_now_is_added_in_place_while_the_table_is_empty()
    {
        const string Change = "alter entity Customer { add seen: DateTime @default(std::now()); }";

        await using var database = SqliteAppliedDatabase.Create();

        await database.AppliesAsync(Shop, Change);

        await Assert.That(await RanAsync(database)).DoesNotContain("goodb_rebuild");
        await Assert.That(await database.DifferenceAsync(Shop, Change)).IsEmpty();
    }

    [Test]
    public async Task A_member_with_the_default_of_now_is_added_by_a_rebuild_when_the_table_has_rows()
    {
        const string Change = "alter entity Customer { add seen: DateTime @default(std::now()); }";

        await using var database = await WithRowsAsync();
        var orders = await database.DataAsync("shop.order");

        await database.AppliesAsync(Shop, Change);

        await Assert.That(await RanAsync(database)).Contains("goodb_rebuild");
        await Assert.That(await database.DataAsync("shop.order")).IsEquivalentTo(orders);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, mail, seen IS NOT NULL FROM \"shop.customer\" ORDER BY id"
                )
            )
            .IsEquivalentTo(["1|a@x|1", "2|b@x|1"]);

        await Assert.That(await database.DifferenceAsync(Shop, Change)).IsEmpty();
    }

    [Test]
    public async Task A_rule_that_rows_break_refuses_the_migration_and_leaves_the_rows()
    {
        const string Change = "alter entity Order { add @check(total < 6, name: \"cap\"); }";

        await using var database = await WithRowsAsync();
        var orders = await database.DataAsync("shop.order");

        var report = await database.ApplyAsync(Shop, Change);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM244");
        await Assert.That(await database.DataAsync("shop.order")).IsEquivalentTo(orders);
        await Assert.That(await database.DifferenceAsync(Shop)).IsEmpty();
        await Assert.That((await database.RecordedSqlAsync()).Count).IsEqualTo(1);
    }

    // A database made by hand may give one name to two constraints of a table, and DROP CONSTRAINT then takes the
    // first that has it, or refuses. SQLite refuses a 'unique' or a key: the table is rebuilt instead.
    [Test]
    public async Task A_foreign_key_that_sqlite_refuses_to_drop_is_removed_by_a_rebuild()
    {
        const string Change = "alter entity Order { keep customer; }";

        var shop = Shop.Replace(
            "total: Int @min(0);",
            "total: Int @min(0) @unique(name: \"shared\");"
        );

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(shop);
        await database.ExecuteAsync(Rows);
        await database.RenameForeignKeyAsync("shop.order", "shared");
        var orders = await database.DataAsync("shop.order");

        await database.AppliesAsync(shop, Change);

        await Assert.That(await RanAsync(database)).Contains("goodb_rebuild");
        await Assert.That(await database.DataAsync("shop.order")).IsEquivalentTo(orders);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT count(*) FROM pragma_foreign_key_list('shop.order')"
                )
            )
            .IsEquivalentTo(["0"]);
    }

    // With the name of a check, SQLite drops the check and says nothing. The alterer looks at what went, and the
    // rebuild that follows refuses the check that no migration declares.
    [Test]
    public async Task A_drop_that_would_take_a_check_of_the_same_name_is_not_made()
    {
        const string Change = "alter entity Order { keep customer; }";

        await using var database = await WithRowsAsync();

        await database.RewriteAsync(
            "shop.order",
            x =>
                x.Replace(
                    "\"total\" INTEGER NOT NULL",
                    "\"total\" INTEGER NOT NULL CONSTRAINT \"shared\" CHECK (\"total\" < 1000)"
                )
        );

        await database.RenameForeignKeyAsync("shop.order", "shared");
        var before = await database.TableSqlAsync("shop.order");

        var report = await database.ApplyAsync(Shop, Change);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM249");
        await Assert.That(await database.TableSqlAsync("shop.order")).IsEqualTo(before);
    }
}
