using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031, "SQLite": the changes that no <c>ALTER TABLE</c> makes, by a rebuild of the table. Every row keeps its values,
/// and the schema is that of the files; what the rebuild would lose refuses the migration, which then changes nothing.
/// </summary>
public sealed class SqliteRebuildMigrationTests
{
    private const string Shop = """
        create module shop;
        create entity Customer {
          id: Int @primary @generated;
          mail: String @unique;
          level: Int @default(1);
          code: String?;
        }
        create entity Order {
          id: Int @primary;
          customer: Customer;
          total: Int @min(0);
          note: String?;
        }
        """;

    private const string Rows = """
        INSERT INTO "shop.customer" (id, mail, level, code) VALUES (1, 'a@x', 1, 'c1'), (2, 'b@x', 5, NULL);
        INSERT INTO "shop.order" (id, customer_id, total, note) VALUES (10, 1, 5, 'n'), (11, 2, 7, NULL);
        """;

    private const string NewDefault = "alter entity Customer { alter level: Int @default(2); }";

    private static readonly string[] Tables = ["shop.customer", "shop.order"];

    private static async Task<SqliteAppliedDatabase> WithRowsAsync()
    {
        var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Shop);
        await database.ExecuteAsync(Rows);

        return database;
    }

    private static async Task<List<string>> DataAsync(SqliteAppliedDatabase database)
    {
        var data = new List<string>();

        foreach (var table in Tables)
        {
            data.AddRange((await database.DataAsync(table)).Select(x => $"{table}: {x}"));
        }

        return data;
    }

    private static async Task RebuildsAsync(SqliteAppliedDatabase database, string change)
    {
        await database.AppliesAsync(Shop, change);

        await Assert.That((await database.RecordedSqlAsync())[^1]).Contains("goodb_rebuild");
        await Assert.That(await database.DifferenceAsync(Shop, change)).IsEmpty();
        await Assert.That(await database.ForeignKeysOfASessionAsync()).IsEqualTo(1);

        await Assert
            .That(await database.RowsAsync("SELECT count(*) FROM pragma_foreign_key_check"))
            .IsEquivalentTo(["0"]);
    }

    // The migration is refused with this code, and the database is as it was, to the last row and statement.
    private static async Task<string> RefusesAsync(
        SqliteAppliedDatabase database,
        string code,
        params string[] migrations
    )
    {
        var before = await database.EverythingAsync();

        var report = await database.ApplyAsync(migrations);

        await Assert.That(report.Refusal?.Code).IsEqualTo(code);
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
        await Assert.That(await database.ForeignKeysOfASessionAsync()).IsEqualTo(1);

        return report.Refusal!.Message;
    }

    [Test]
    [Arguments(NewDefault)]
    [Arguments("alter entity Customer { alter level: Int; }")]
    [Arguments("alter entity Customer { alter mail: String; }")]
    [Arguments("alter entity Customer { alter code: String? @unique; }")]
    [Arguments("alter entity Order { add unique(customer, total); }")]
    [Arguments("alter entity Customer { drop mail; }")]
    [Arguments(
        "alter entity Customer { alter level: Int @default(2); rename mail to email; drop code; }"
    )]
    [Arguments("alter entity Order { alter note: String @default(\"x\") = \"none\"; }")]
    public async Task A_rebuild_keeps_every_row_and_gives_the_schema(string change)
    {
        await using var database = await WithRowsAsync();

        var orders = await database.RowsAsync(
            "SELECT id, customer_id, total FROM \"shop.order\" ORDER BY id"
        );

        var customers = await database.RowsAsync(
            "SELECT id, level FROM \"shop.customer\" ORDER BY id"
        );

        await RebuildsAsync(database, change);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, customer_id, total FROM \"shop.order\" ORDER BY id"
                )
            )
            .IsEquivalentTo(orders);

        await Assert
            .That(await database.RowsAsync("SELECT id, level FROM \"shop.customer\" ORDER BY id"))
            .IsEquivalentTo(customers);
    }

    // What the guard reads of a table has to be what Goodb wrote, however a number is written.
    [Test]
    [Arguments("Double @default(0.5)")]
    [Arguments("Double @default(-2.5)")]
    [Arguments("Decimal @default(1.5)")]
    [Arguments("Int @default(-1)")]
    [Arguments("Double @default(100000000000000000000.0)")]
    [Arguments("String @default(\"a.b -1 ''\")")]
    [Arguments("Bool @default(false)")]
    public async Task A_table_with_a_default_is_rebuilt(string member)
    {
        var shop = Shop.Replace("  code: String?;", $"  code: String?;\n  rate: {member};");

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(shop);
        await database.ExecuteAsync(Rows);

        await database.AppliesAsync(shop, NewDefault);

        await Assert.That((await database.RecordedSqlAsync())[^1]).Contains("goodb_rebuild");
        await Assert.That(await database.DifferenceAsync(shop, NewDefault)).IsEmpty();
    }

    [Test]
    public async Task A_restored_reference_gets_its_foreign_key_by_a_rebuild()
    {
        const string Keep = "alter entity Order { keep customer; }";
        const string Restore = "alter entity Order { restore customer: Customer; }";

        await using var database = await WithRowsAsync();
        await database.AppliesAsync(Shop, Keep);
        var data = await DataAsync(database);

        await database.AppliesAsync(Shop, Keep, Restore);

        await Assert.That((await database.RecordedSqlAsync())[^1]).Contains("goodb_rebuild");
        await Assert.That(await DataAsync(database)).IsEquivalentTo(data);
        await Assert.That(await database.DifferenceAsync(Shop, Keep, Restore)).IsEmpty();
    }

    [Test]
    public async Task A_restored_reference_over_rows_without_their_target_is_refused()
    {
        const string Keep = "alter entity Order { keep customer; }";
        const string Restore = "alter entity Order { restore customer: Customer; }";

        await using var database = await WithRowsAsync();
        await database.AppliesAsync(Shop, Keep);
        await database.ExecuteAsync("UPDATE \"shop.order\" SET customer_id = 99 WHERE id = 10");

        var message = await RefusesAsync(database, "ORM244", Shop, Keep, Restore);

        await Assert.That(message).Contains("LEFT JOIN \"shop.customer\"");
    }

    [Test]
    [Arguments("alter entity Order { add unique(total); }", "UPDATE \"shop.order\" SET total = 5")]
    [Arguments("alter entity Order { alter note: String; add unique(total); }", "SELECT 1")]
    [Arguments(
        "alter entity Order { add unique(customer); add check(total < 6, name: \"cap\"); }",
        "SELECT 1"
    )]
    public async Task Rows_that_the_new_table_refuses_leave_the_old_one(
        string change,
        string arrange
    )
    {
        await using var database = await WithRowsAsync();
        await database.ExecuteAsync(arrange);

        var message = await RefusesAsync(database, "ORM244", Shop, change);

        // The query that the refusal gives runs on the database as it is.
        var query = message[message.IndexOf("SELECT", StringComparison.Ordinal)..].Split(';')[0];
        await Assert.That(await database.RowsAsync(query)).IsNotEmpty();
    }

    // The twelve steps drop the old table: with foreign keys on, that would delete the rows that cascade from it.
    [Test]
    public async Task Rows_that_cascade_from_a_rebuilt_table_stay()
    {
        await using var database = await WithRowsAsync();

        await database.ExecuteAsync(
            """
            CREATE TABLE audit (id INTEGER PRIMARY KEY, customer INTEGER REFERENCES "shop.customer" (id) ON DELETE CASCADE);
            INSERT INTO audit VALUES (1, 1), (2, 2);
            """
        );

        await database.AppliesAsync(Shop, NewDefault);

        await Assert.That(await database.DataAsync("audit")).IsEquivalentTo(["1|1", "2|2"]);
        await Assert.That(await database.ForeignKeysOfASessionAsync()).IsEqualTo(1);
    }

    [Test]
    public async Task A_delete_that_counts_on_a_cascade_is_refused()
    {
        await using var database = await WithRowsAsync();

        await database.ExecuteAsync(
            """
            CREATE TABLE audit (id INTEGER PRIMARY KEY, customer INTEGER REFERENCES "shop.customer" (id) ON DELETE CASCADE);
            INSERT INTO audit VALUES (1, 1);
            """
        );

        await RefusesAsync(
            database,
            "ORM244",
            Shop,
            "sql { DELETE FROM \"shop.order\"; DELETE FROM \"shop.customer\" }"
        );
    }

    [Test]
    public async Task Indexes_and_triggers_are_made_again_with_the_new_names()
    {
        const string Change =
            "alter entity Customer { rename mail to email; rename code to tag; alter level: Int @default(2); }";

        await using var database = await WithRowsAsync();

        await database.ExecuteAsync(
            """
            CREATE TABLE log (what TEXT);
            CREATE INDEX by_hand ON "shop.customer" (lower(code)) WHERE mail <> '';
            CREATE TRIGGER noted AFTER UPDATE OF code ON "shop.customer" BEGIN INSERT INTO log VALUES (new.mail); END;
            """
        );

        await database.AppliesAsync(Shop, Change);

        await Assert
            .That(await database.RowsAsync("SELECT sql FROM sqlite_schema WHERE name = 'by_hand'"))
            .IsEquivalentTo([
                "CREATE INDEX by_hand ON \"shop.customer\" (lower(\"tag\")) WHERE \"email\" <> ''",
            ]);

        await database.ExecuteAsync("UPDATE \"shop.customer\" SET tag = 't' WHERE id = 1");
        await Assert.That(await database.DataAsync("log")).IsEquivalentTo(["'a@x'"]);
    }

    // A temporary table that counts up has a sequence of its own, which SQLite reads before that of the database.
    [Test]
    [Arguments("")]
    [Arguments(
        "sql { CREATE TEMP TABLE scratch (i INTEGER PRIMARY KEY AUTOINCREMENT); INSERT INTO scratch DEFAULT VALUES } "
    )]
    public async Task A_generated_key_gives_no_number_a_second_time(string before)
    {
        await using var database = await WithRowsAsync();

        await database.ExecuteAsync(
            """
            INSERT INTO "shop.customer" (mail, level) VALUES ('c@x', 1);
            DELETE FROM "shop.customer" WHERE mail = 'c@x';
            """
        );

        await database.AppliesAsync(Shop, before + NewDefault);
        await database.ExecuteAsync("INSERT INTO \"shop.customer\" (mail) VALUES ('d@x')");

        await Assert
            .That(await database.RowsAsync("SELECT id FROM \"shop.customer\" WHERE mail = 'd@x'"))
            .IsEquivalentTo(["4"]);
    }

    [Test]
    [Arguments("ALTER TABLE \"shop.customer\" ADD COLUMN legacy_ref TEXT DEFAULT 'kept'")]
    [Arguments("ALTER TABLE \"shop.customer\" ADD CONSTRAINT by_hand CHECK (level < 100)")]
    [Arguments("CREATE VIEW v AS SELECT mail FROM \"shop.customer\"")]
    [Arguments("CREATE VIEW v AS SELECT * FROM \"SHOP.CUSTOMER\"")]
    [Arguments(
        "CREATE TABLE t (i INT); CREATE TRIGGER w AFTER INSERT ON t BEGIN DELETE FROM \"shop.customer\" WHERE id = new.i; END"
    )]
    [Arguments("CREATE VIEW v AS SELECT * FROM missing_table")]
    public async Task What_no_migration_declares_refuses_the_rebuild(string byHand)
    {
        await using var database = await WithRowsAsync();

        // A broken view is made by dropping what it reads.
        await database.ExecuteAsync(
            byHand.EndsWith("missing_table", StringComparison.Ordinal)
                ? "CREATE TABLE missing_table (i INT); " + byHand + "; DROP TABLE missing_table"
                : byHand
        );

        await RefusesAsync(database, "ORM249", Shop, NewDefault);
    }

    [Test]
    [Arguments("\"code\" TEXT", "\"code\" INTEGER")]
    [Arguments("\"code\" TEXT", "\"code\" TEXT COLLATE NOCASE")]
    [Arguments("\"code\" TEXT", "\"code\" TEXT DEFAULT 'z'")]
    [Arguments("\"code\" TEXT", "\"code\" TEXT UNIQUE ON CONFLICT REPLACE")]
    [Arguments("\"code\" TEXT", "\"code\" TEXT, \"twice\" TEXT GENERATED ALWAYS AS (code || code)")]
    public async Task A_table_that_is_not_as_declared_refuses_the_rebuild(string from, string to)
    {
        await using var database = await WithRowsAsync();

        await database.ExecuteAsync(
            $"""
            PRAGMA foreign_keys = OFF;
            CREATE TABLE by_hand AS SELECT * FROM "shop.customer";
            PRAGMA writable_schema = ON;
            UPDATE sqlite_schema SET sql = replace(sql, '{from.Replace("'", "''")}', '{to.Replace(
                "'",
                "''"
            )}') WHERE name = 'shop.customer';
            PRAGMA writable_schema = RESET;
            DROP TABLE by_hand;
            """
        );

        await Assert.That(await database.TableSqlAsync("shop.customer")).Contains(to);

        var sql = await database.TableSqlAsync("shop.customer");
        var report = await database.ApplyAsync(Shop, NewDefault);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM249");
        await Assert.That(await database.TableSqlAsync("shop.customer")).IsEqualTo(sql);
    }

    [Test]
    [Arguments("shop.customer", " STRICT")]
    [Arguments("shop.order", " WITHOUT ROWID")]
    public async Task A_table_with_an_option_that_no_migration_gives_refuses_the_rebuild(
        string table,
        string option
    )
    {
        const string Change =
            "alter entity Customer { alter level: Int @default(2); } "
            + "alter entity Order { add unique(total); }";

        await using var database = await WithRowsAsync();
        await database.RewriteAsync(table, x => x + option);

        var message = await RefusesAsync(database, "ORM249", Shop, Change);

        await Assert.That(message).Contains(table);
    }

    // The column of a Decimal is a text, so the copy changes how the number is stored.
    [Test]
    public async Task A_type_is_widened_to_one_that_is_stored_otherwise()
    {
        const string Change =
            "alter entity Order { alter total: Decimal @min(0); alter id: Long @primary; }";

        await using var database = await WithRowsAsync();
        await database.ExecuteAsync("UPDATE \"shop.order\" SET total = 2147483647 WHERE id = 10");

        await RebuildsAsync(database, Change);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, typeof(total), total FROM \"shop.order\" ORDER BY id"
                )
            )
            .IsEquivalentTo(["10|text|2147483647", "11|text|7"]);
    }

    // SQLite does not read the body of a trigger when it is made: one made again would fail at the next write.
    [Test]
    [Arguments("CREATE INDEX by_hand ON \"shop.customer\" (level) WHERE \"code\" IS NOT NULL")]
    [Arguments(
        "CREATE TABLE log (c TEXT); CREATE TRIGGER by_hand AFTER UPDATE ON \"shop.customer\" "
            + "BEGIN INSERT INTO log VALUES (new.code); END"
    )]
    public async Task What_names_a_dropped_column_refuses_the_rebuild(string byHand)
    {
        await using var database = await WithRowsAsync();
        await database.ExecuteAsync(byHand);

        var message = await RefusesAsync(
            database,
            "ORM249",
            Shop,
            "alter entity Customer { alter level: Int @default(2); drop code; }"
        );

        await Assert.That(message).Contains("by_hand");
    }

    // The number of a row is copied by one of these names, and what refers to the row by it would lose it.
    [Test]
    public async Task A_table_that_hides_the_number_of_its_rows_refuses_the_rebuild()
    {
        const string Hiding =
            "create module app; create entity Row { code: String @primary; a: Int @column(\"rowid\"); "
            + "b: Int @column(\"_rowid_\"); c: Int @column(\"oid\"); }";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Hiding);
        await database.ExecuteAsync("INSERT INTO \"app.row\" VALUES ('x', 1, 2, 3)");

        await RefusesAsync(
            database,
            "ORM249",
            Hiding,
            "alter entity Row { alter a: Int @column(\"rowid\") @default(4); }"
        );
    }

    [Test]
    [Arguments("drop entity Order;", "ALTER TABLE \"shop.order\" ADD COLUMN legacy_ref TEXT")]
    [Arguments("drop entity Order;", "CREATE VIEW v AS SELECT * FROM \"shop.order\"")]
    public async Task A_drop_of_a_table_that_holds_what_is_not_declared_is_refused(
        string change,
        string byHand
    )
    {
        await using var database = await WithRowsAsync();
        await database.ExecuteAsync(byHand);

        await RefusesAsync(database, "ORM249", Shop, change);
    }

    [Test]
    public async Task A_drop_of_a_table_that_a_table_of_no_migration_refers_to_is_refused()
    {
        await using var database = await WithRowsAsync();

        await database.ExecuteAsync(
            """
            CREATE TABLE audit (id INTEGER PRIMARY KEY, o INTEGER REFERENCES "shop.order" (id) ON DELETE CASCADE);
            INSERT INTO audit VALUES (1, 10);
            """
        );

        await RefusesAsync(database, "ORM249", Shop, "drop entity Order;");
    }

    // A failure in a later statement takes back the rebuild that came before it.
    [Test]
    public async Task A_statement_that_fails_after_a_rebuild_takes_it_back()
    {
        await using var database = await WithRowsAsync();

        await RefusesAsync(
            database,
            "ORM251",
            Shop,
            NewDefault + " sql { INSERT INTO nowhere VALUES (1) }"
        );
    }

    // A computed whole number is converted in a way that only the text written for SQLite says.
    [Test]
    public async Task A_check_over_a_computed_whole_number_holds_in_a_migrated_table()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.AppliesAsync(
            "create module app; create entity Above { id: Int @primary; count: Int; price: Decimal; rules { check(price >= count + 1); } }"
        );

        await using var session = await database.DataSource.OpenAsync();

        await session.ExecuteAsync(
            new AdmittedStatement(
                new PreparedStatement(
                    "INSERT INTO \"app.above\" (id, count, price) VALUES (1, 0, '1')"
                )
            )
        );

        await Assert
            .That(async () =>
                await session.ExecuteAsync(
                    new AdmittedStatement(
                        new PreparedStatement(
                            "INSERT INTO \"app.above\" (id, count, price) VALUES (2, 0, '0.9999999999999999999999')"
                        )
                    )
                )
            )
            .ThrowsException();
    }
}
