using System.Text.RegularExpressions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031, "SQLite": what a database made by hand, or a <c>sql</c> block, may set against the guards of a migration.
/// </summary>
public sealed class SqliteMigrationGuardTests
{
    private const string Shop = """
        create module shop;
        create entity Customer { id: Int @primary; level: Int @default(1); }
        create entity Order { id: Int @primary; customer: Customer; total: Int; }
        """;

    private const string Rows = """
        INSERT INTO "shop.customer" (id, level) VALUES (1, 1), (2, 5);
        INSERT INTO "shop.order" (id, customer_id, total) VALUES (10, 1, 5), (11, 2, 7);
        """;

    private static async Task<SqliteAppliedDatabase> WithRowsAsync()
    {
        var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Shop);
        await database.ExecuteAsync(Rows);

        return database;
    }

    private static async Task RefusesAsync(
        SqliteAppliedDatabase database,
        string code,
        params string[] migrations
    )
    {
        var before = await database.EverythingAsync();

        var report = await database.ApplyAsync(migrations);

        await Assert.That(report.Refusal?.Code).IsEqualTo(code);
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    // With the setting on, a rename leaves a view under the old name, and the guard would not see it.
    [Test]
    [Arguments("drop entity Order;")]
    [Arguments("alter entity Order { alter total: Int @default(0); }")]
    public async Task A_sql_block_that_sets_the_legacy_rename_does_not_blind_the_guards(
        string change
    )
    {
        await using var database = await WithRowsAsync();
        await database.ExecuteAsync("CREATE VIEW v AS SELECT total FROM \"shop.order\"");

        await RefusesAsync(
            database,
            "ORM249",
            Shop,
            "sql { PRAGMA legacy_alter_table = 1 } " + change
        );
    }

    [Test]
    public async Task A_sql_block_that_ignores_checks_does_not_let_rows_past_a_new_one()
    {
        await using var database = await WithRowsAsync();

        await RefusesAsync(
            database,
            "ORM244",
            Shop,
            "sql { PRAGMA ignore_check_constraints = 1 } "
                + "alter entity Order { alter total: Int @default(0); add @check(total < 6, name: \"cap\"); }"
        );
    }

    // One shell runs the whole script: what a block sets would hold for every migration after it.
    [Test]
    public async Task What_a_sql_block_sets_does_not_outlive_it_in_a_script()
    {
        await using var database = await WithRowsAsync();

        var script = MigrationScript
            .Write(
                SqliteDirectory(
                    Shop,
                    "alter entity Order { add @check(total < 100, name: \"cap\"); }",
                    "sql { PRAGMA ignore_check_constraints = 1 }",
                    "sql { UPDATE \"shop.order\" SET total = 500 }"
                ).Sequence,
                SqliteAppliedDatabase.ToolVersion,
                from: 2
            )
            .Script!;

        await Assert.That(await database.RunScriptAsync(script)).Contains("constraint failed");

        await Assert
            .That(await database.RowsAsync("SELECT total FROM \"shop.order\" ORDER BY id"))
            .IsEquivalentTo(["5", "7"]);
    }

    // A query that checks the rows may fail on any of them, and what comes after it has then not to run.
    [Test]
    public async Task A_query_of_a_sql_block_that_fails_on_a_later_row_stops_the_migration()
    {
        await using var database = await WithRowsAsync();

        await RefusesAsync(
            database,
            "ORM251",
            Shop,
            "sql { SELECT CASE id WHEN 11 THEN abs(-9223372036854775808) ELSE 1 END FROM \"shop.order\" ORDER BY id; "
                + "DELETE FROM \"shop.order\"; }"
        );
    }

    // The table says the old name of the column that it refers to until that column is renamed.
    [Test]
    [Arguments(
        "create module app; create entity Node { id: Int @primary; parent: Node?; n: Int?; }",
        "alter entity Node { rename id to key; alter n: Int? @unique; }"
    )]
    [Arguments(
        "create module app; create entity Node { id: Int @primary; } create entity Leaf { id: Int @primary; node: Node; n: Int?; }",
        "alter entity Leaf { alter n: Int? @unique; } alter entity Node { rename id to key; }"
    )]
    public async Task A_table_that_refers_to_a_renamed_key_is_rebuilt(string first, string change)
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(first);

        await database.AppliesAsync(first, change);

        await Assert.That((await database.RecordedSqlAsync())[^1]).Contains("goodb_rebuild");
        await Assert.That(await database.DifferenceAsync(first, change)).IsEmpty();
    }

    [Test]
    public async Task A_check_with_the_name_of_a_not_null_is_removed_without_it()
    {
        const string Add = "alter entity Order { add @check(total < 100, name: \"cap\"); }";
        const string Remove = "alter entity Order { remove constraint \"cap\"; }";

        await using var database = await WithRowsAsync();
        await database.AppliesAsync(Shop, Add);

        await database.RewriteAsync(
            "shop.order",
            x =>
                x.Replace(
                    "\"total\" INTEGER NOT NULL",
                    "\"total\" INTEGER CONSTRAINT \"cap\" NOT NULL"
                )
        );

        await database.AppliesAsync(Shop, Add, Remove);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT \"notnull\" FROM pragma_table_info('shop.order') WHERE name = 'total'"
                )
            )
            .IsEquivalentTo(["1"]);

        await Assert.That(await database.DifferenceAsync(Shop, Add, Remove)).IsEmpty();
    }

    [Test]
    public async Task A_temporary_trigger_of_a_sql_block_refuses_the_rebuild()
    {
        await using var database = await WithRowsAsync();

        await RefusesAsync(
            database,
            "ORM249",
            Shop,
            "sqlite::sql { CREATE TEMP TRIGGER noted AFTER INSERT ON \"shop.order\" BEGIN SELECT 1; END } "
                + "alter entity Order { alter total: Int @default(0); }"
        );
    }

    [Test]
    public async Task Rows_without_the_parent_of_a_key_that_names_no_column_are_told()
    {
        await using var database = await WithRowsAsync();

        await database.ExecuteAsync(
            """
            CREATE TABLE audit (o INTEGER REFERENCES "shop.order");
            INSERT INTO audit VALUES (10);
            """
        );

        await RefusesAsync(
            database,
            "ORM244",
            Shop,
            "sql { DELETE FROM \"shop.order\" WHERE id = 10 }"
        );
    }

    // A key with an action is none that a migration gives, so it is not one that is known to be missing: left there, it
    // would go on deleting the rows that the reference no longer holds.
    [Test]
    [Arguments("CONSTRAINT \"k\" FOREIGN KEY (\"customer_id\") REFERENCES", "")]
    [Arguments("FOREIGN KEY (\"customer_id\") REFERENCES", "")]
    [Arguments(
        "CONSTRAINT \"other\" UNIQUE (\"total\") ON CONFLICT REPLACE",
        " remove constraint \"other\";"
    )]
    public async Task A_constraint_that_may_be_in_what_is_not_understood_is_not_taken_for_missing(
        string constraint,
        string change
    )
    {
        await using var database = await WithRowsAsync();

        await database.RewriteAsync(
            "shop.order",
            x =>
                constraint.EndsWith("REFERENCES", StringComparison.Ordinal)
                    ? Regex.Replace(
                        x,
                        "CONSTRAINT \"[^\"]*\" FOREIGN KEY \\(\"customer_id\"\\) REFERENCES (.*)\\)$",
                        constraint + " $1 ON DELETE CASCADE)"
                    )
                    : x[..^1] + ", " + constraint + ")"
        );

        await RefusesAsync(
            database,
            "ORM249",
            Shop,
            change.Length == 0
                ? "alter entity Order { keep customer; }"
                : "alter entity Order {" + change + " }"
        );
    }

    // 'on delete restrict' is read since 076: a rule that no migration gave still refuses the rebuild that would lose it.
    [Test]
    public async Task A_rebuild_does_not_lose_a_delete_restrict_rule_that_no_migration_gave()
    {
        await using var database = await WithRowsAsync();

        await database.RewriteAsync(
            "shop.order",
            x =>
                Regex.Replace(
                    x,
                    "(FOREIGN KEY \\(\"customer_id\"\\) REFERENCES .*)\\)$",
                    "$1 ON DELETE RESTRICT)"
                )
        );

        await RefusesAsync(
            database,
            "ORM249",
            Shop,
            "alter entity Order { alter total: Int @default(0); }"
        );

        await Assert
            .That(await database.TableSqlAsync("shop.order"))
            .Contains("ON DELETE RESTRICT");
    }

    // A check that is found is dropped in place, whatever else the table holds that no migration gives.
    [Test]
    public async Task A_check_of_a_table_with_an_option_is_dropped_in_place()
    {
        var shop = Shop.Replace("total: Int;", "total: Int @min(0);");

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(shop);
        await database.ExecuteAsync(Rows);
        await database.RewriteAsync("shop.order", x => x + " STRICT");
        var orders = await database.DataAsync("shop.order");

        await database.AppliesAsync(shop, "alter entity Order { alter total: Int; }");

        await Assert.That(await database.TableSqlAsync("shop.order")).DoesNotContain("CHECK");
        await Assert.That(await database.DataAsync("shop.order")).IsEquivalentTo(orders);
    }

    // By a count alone the row that is mended would hide the one that is orphaned.
    // Where rows have no number they cannot be told apart, so none is known to have been there.
    [Test]
    [Arguments("UPDATE \"app.child\" SET a_id = 1, b_id = 98 WHERE id = 1", "")]
    [Arguments("UPDATE \"app.child\" SET a_id = CASE id WHEN 1 THEN 1 ELSE 98 END", "")]
    [Arguments(
        "UPDATE \"app.child\" SET a_id = CASE id WHEN 1 THEN 1 ELSE 98 END",
        " WITHOUT ROWID"
    )]
    public async Task A_row_that_is_mended_does_not_hide_one_that_is_orphaned(
        string update,
        string option
    )
    {
        const string Family =
            "create module app; create entity Parent { id: Int @primary; } "
            + "create entity Child { id: Int @primary; a: Parent?; b: Parent?; }";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Family);

        await database.ExecuteAsync(
            """
            PRAGMA foreign_keys = OFF;
            INSERT INTO "app.parent" VALUES (1);
            INSERT INTO "app.child" (id, a_id, b_id) VALUES (1, 99, 1), (2, 1, 1);
            """
        );

        const string Untouched = "sql { UPDATE \"app.child\" SET b_id = NULL WHERE id = 2 }";

        // An orphan that is left as it was refuses nothing.
        await database.AppliesAsync(Family, Untouched);

        if (option.Length > 0)
        {
            await database.RewriteAsync("app.child", x => x + option);
        }

        var before = await database.EverythingAsync();

        await RefusesAsync(database, "ORM244", Family, Untouched, $"sql {{ {update} }}");

        var script = MigrationScript
            .Write(
                SqliteDirectory(Family, Untouched, $"sql {{ {update} }}").Sequence,
                SqliteAppliedDatabase.ToolVersion,
                from: 3
            )
            .Script!;

        await Assert.That(await database.RunScriptAsync(script)).Contains("without the row");
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_baseline_says_that_it_could_not_compare_the_constraints_of_a_table()
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            """
            CREATE TABLE "shop.customer" (id INTEGER NOT NULL PRIMARY KEY, level INTEGER);
            CREATE TABLE "shop.order" (id INTEGER NOT NULL PRIMARY KEY, customer_id INTEGER REFERENCES "shop.customer" (id) ON DELETE CASCADE, total INTEGER);
            """
        );

        var report = await new MigrationRecorder(
            SqliteDirectory(Shop),
            database.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes.Any(x => x.Contains("not compared"))).IsTrue();
    }

    // Each key of each table is counted apart: a script that mends one row and orphans another stops.
    [Test]
    public async Task A_script_that_mends_one_orphan_and_makes_another_stops()
    {
        await using var database = await WithRowsAsync();

        await database.ExecuteAsync(
            """
            CREATE TABLE audit (o INTEGER REFERENCES "shop.order" (id));
            PRAGMA foreign_keys = OFF;
            INSERT INTO audit VALUES (99);
            PRAGMA foreign_keys = ON;
            """
        );

        var before = await database.EverythingAsync();

        var script = MigrationScript
            .Write(
                SqliteDirectory(
                    Shop,
                    "sql { DELETE FROM audit; DELETE FROM \"shop.customer\" WHERE id = 1 }"
                ).Sequence,
                SqliteAppliedDatabase.ToolVersion,
                from: 2
            )
            .Script!;

        await Assert.That(await database.RunScriptAsync(script)).Contains("without the row");
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    // The next migration of the run, and whoever takes the session after it, find the keys enforced.
    [Test]
    [Arguments("alter entity Order { alter total: Int @default(0); }")]
    [Arguments("sql { INSERT INTO nowhere VALUES (1) }")]
    public async Task A_run_leaves_its_session_with_foreign_keys_on(string change)
    {
        await using var database = await WithRowsAsync();

        await using var held = await SqliteMigrationDatabase.Instance.LockAsync(
            database.DataSource,
            CancellationToken.None
        );

        var migration = SqliteDirectory(Shop, change).Sequence.Migrations[1];

        await new MigrationRun(
            held,
            SqliteMigrationDatabase.Instance.HistoryOf(held.Session, HistorySchema.Default),
            SqliteMigrationDatabase.Instance.ExecutionOfAMigration(),
            migration,
            [],
            SqliteAppliedDatabase.ToolVersion
        ).RunAsync(CancellationToken.None);

        await Assert
            .That(
                await new SqliteCatalog(held.Session).NumberAsync(
                    "PRAGMA foreign_keys",
                    CancellationToken.None
                )
            )
            .IsEqualTo(1);
    }
}
