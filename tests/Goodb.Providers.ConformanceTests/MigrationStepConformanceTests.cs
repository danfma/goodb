using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Translation;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031, piece G: the steps of a replay as operations. Each file is applied to PostgreSQL, the catalog is that of the
/// schema they give with what is kept, and the rows that were there keep their values.
/// </summary>
public sealed class MigrationStepConformanceTests
{
    private const string Shop = """
        create module shop;
        create entity Customer {
          id: Int @primary;
          mail: String @unique;
          notes: String? @max_length(20);
          fax: String?;
        }
        create @unique(customer, total) @check(total < 1000 || customer != id) entity Order {
          id: Int @primary;
          customer: Customer;
          total: Int @min(0);
        }
        """;

    private const string Rows = """
        sql {
          INSERT INTO shop.customer (id, mail, notes, fax) VALUES (1, 'a@x', 'n1', 'f1'), (2, 'b@x', NULL, NULL);
          INSERT INTO shop."order" (id, customer_id, total) VALUES (10, 1, 5), (11, 2, 7);
        }
        """;

    private const string CustomerRows = "SELECT * FROM shop.customer ORDER BY id";

    [Test]
    public async Task A_first_migration_with_keys_in_any_order_gives_the_schema()
    {
        await AppliesAsync(
            """
            create module app;
            create entity Team { id: Int @primary; lead: User?; }
            create entity User { id: Long @primary; team: Team; boss: User?; }
            """
        );
    }

    [Test]
    public async Task A_reference_declared_before_its_target_is_typed_by_the_key_it_gets()
    {
        await AppliesAsync(
            "create module app; create entity Team { id: Int @primary; lead: User?; } "
                + "sql { SELECT 1 } create entity User { id: Long @primary; }"
        );
    }

    [Test]
    public async Task Members_are_added_and_altered_and_the_rows_stay()
    {
        await using var database = await AppliesAsync(
            Shop,
            Rows,
            """
            alter entity Customer {
              add phone: String = "0";
              add code: Int? = 4;
              add active: Bool?;
              add level: Int @default(1);
              alter notes: String = "none";
              alter fax: String? @max_length(40);
            }
            """
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, notes, phone, code, level FROM shop.customer ORDER BY id"
                )
            )
            .IsEquivalentTo(["1|n1|0|4|1", "2|none|0|4|1"]);
    }

    [Test]
    public async Task A_keep_takes_the_key_the_rules_and_not_null_away_and_leaves_the_column()
    {
        await using var database = await AppliesAsync(
            Shop,
            Rows,
            """
            alter entity Order { keep customer; keep total; }
            alter entity Customer { keep mail; }
            """,
            "sql { INSERT INTO shop.\"order\" (id) VALUES (12); DELETE FROM shop.customer WHERE id = 1; }"
        );

        await Assert
            .That(
                string.Join(
                    ';',
                    await database.RowsAsync(
                        "SELECT id, total, customer_id FROM shop.\"order\" ORDER BY id"
                    )
                )
            )
            .IsEqualTo("10|5|1;11|7|2;12||");
    }

    [Test]
    public async Task A_kept_member_keeps_its_default_and_comes_back()
    {
        await using var database = await AppliesAsync(
            "create module app; create entity Item { id: Int @primary; kind: String @default(\"a\") @unique; "
                + "version: Int @concurrency; }",
            "sql { INSERT INTO app.item (id, kind, version) VALUES (1, 'x', 3) }",
            "alter entity Item { keep kind; keep version; }",
            "sql { INSERT INTO app.item (id) VALUES (2) }",
            "alter entity Item { restore kind: String = \"z\"; restore version: Long = 9; }"
        );

        await Assert
            .That(await database.RowsAsync("SELECT * FROM app.item ORDER BY id"))
            .IsEquivalentTo(["1|x|3", "2|a|0"]);
    }

    // 'AppliesAsync' holds the catalog to the schema: a rule that only the replay still has would be told there.
    [Test]
    [Arguments("add @unique(a, b, name: \"u\");", "add @unique(a, b, name: \"u\");")]
    [Arguments("alter a: Int @unique(name: \"u\");", "alter a: Int @unique(name: \"u\");")]
    [Arguments("add @check(a < b, name: \"u\");", "add @check(a < b, name: \"u\");")]
    [Arguments("add @unique(a, b, name: \"u\");", "add @unique(b, a, name: \"u\");")]
    [Arguments("add @unique(a, b, name: \"u\");", "add @unique(a, b, name: \"w\");")]
    public async Task A_constraint_removed_by_its_name_and_said_again_is_there(
        string first,
        string again
    )
    {
        await using var database = await AppliesAsync(
            "create module m; create entity E { id: Int @primary; a: Int; b: Int; }",
            $"alter entity E {{ {first} }}",
            $"alter entity E {{ remove constraint \"u\"; {again} }}"
        );
    }

    [Test]
    public async Task Entities_that_refer_to_each_other_are_dropped()
    {
        await using var database = await AppliesAsync(
            "create module m; create entity A { id: Int @primary; b: B?; } create entity B { id: Int @primary; a: A?; }",
            "alter entity A { keep b; } alter entity B { keep a; }",
            "drop entity A; drop entity B;"
        );
    }

    [Test]
    public async Task Tables_whose_schema_and_name_read_alike_are_told_apart()
    {
        await using var database = await AppliesAsync(
            "create module m; create @table(\"c\", schema: \"a.b\") entity X { id: Int @primary; } "
                + "create @table(\"b.c\", schema: \"a\") entity Y { id: Int @primary; }",
            "alter entity X { add added: Int?; }"
        );
    }

    [Test]
    public async Task A_collection_of_values_is_added_kept_and_restored_over_rows()
    {
        await using var database = await AppliesAsync(
            "create module app; create entity Item { id: Int @primary; tags: Set<String>; }",
            "sql { INSERT INTO app.item (id, tags) VALUES (1, ARRAY['a', 'b']) }",
            "alter entity Item { add sizes: List<Int>; add titles: Map<String, String>; }",
            "alter entity Item { keep tags; keep titles; }",
            "sql { INSERT INTO app.item (id) VALUES (2) }",
            "alter entity Item { restore tags: Set<String>; restore titles: Map<String, String>; }"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, tags::text, sizes::text, titles::text FROM app.item ORDER BY id"
                )
            )
            .IsEquivalentTo(["1|{a,b}|{}|{}", "2|{}|{}|{}"]);
    }

    [Test]
    public async Task A_collection_of_values_is_renamed_and_dropped()
    {
        await using var database = await AppliesAsync(
            "create module app; create entity Item { id: Int @primary; tags: Bag<Long>; old: Map<Int, Decimal>; }",
            "sql { INSERT INTO app.item (id, tags) VALUES (1, ARRAY[3, 3]) }",
            "alter entity Item { rename tags to labels; drop old; }"
        );

        await Assert
            .That(await database.RowsAsync("SELECT id, labels::text FROM app.item"))
            .IsEquivalentTo(["1|{3,3}"]);
    }

    [Test]
    public async Task A_kept_entity_loses_its_keys_and_comes_back_with_them()
    {
        await AppliesAsync(
            Shop,
            Rows,
            "keep entity Order;",
            "sql { DELETE FROM shop.customer WHERE id = 2; DELETE FROM shop.\"order\" WHERE id = 11; }",
            "restore entity Order;"
        );
    }

    [Test]
    public async Task A_restore_over_rows_without_their_target_is_refused_with_the_query()
    {
        var directory = Directory(
            Shop,
            Rows,
            "keep entity Order;",
            "sql { DELETE FROM shop.customer WHERE id = 2 }",
            "restore entity Order;"
        );

        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        ).ApplyAsync(directory);

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM244");
        await Assert.That(report.Refusal.Message).Contains("SELECT child.*");
    }

    [Test]
    public async Task A_renamed_entity_and_members_take_the_names_of_their_constraints_and_keys()
    {
        await using var database = await AppliesAsync(
            Shop,
            Rows,
            """
            alter entity Customer { rename mail to email; rename notes to remark; }
            rename entity Customer to Client;
            alter entity Order { rename customer to client; }
            """
        );

        await Assert
            .That(
                await database.RowsAsync("SELECT client_id, total FROM shop.\"order\" ORDER BY id")
            )
            .IsEquivalentTo(["1|5", "2|7"]);
    }

    [Test]
    public async Task A_rename_that_keeps_its_names_runs_nothing()
    {
        var directory = Directory(
            Shop,
            "alter entity Customer { rename mail to email; alter email: String @column(\"mail\") @unique(name: \"customer_mail_key\"); }",
            "rename entity Customer to Client; alter @table(\"customer\") entity Client;"
        );

        var written = directory.InFileOrder.Migrations;

        await Assert.That(written[1].Statements).IsEmpty();
        await Assert.That(written[2].Statements).IsEmpty();
    }

    [Test]
    public async Task Members_and_entities_exchange_their_names()
    {
        await using var database = await AppliesAsync(
            "create module app; "
                + "create @table(\"one\") entity A { id: Int @primary; x: Int @unique; y: Int @unique; } "
                + "create @table(\"two\") entity B { id: Int @primary; a: A?; }",
            "sql { INSERT INTO app.one VALUES (1, 2, 3); INSERT INTO app.two VALUES (7, 1); }",
            "alter entity A { alter x: Int @column(\"y\") @unique; alter y: Int @column(\"x\") @unique; }",
            "alter @table(\"two\") entity A; alter @table(\"one\") entity B;"
        );

        await Assert
            .That(await database.RowsAsync("SELECT id, x, y FROM app.two"))
            .IsEquivalentTo(["1|3|2"]);
    }

    [Test]
    public async Task A_wider_key_takes_the_columns_that_refer_to_it_and_not_those_that_are_kept()
    {
        await using var database = await AppliesAsync(
            "create module app; create entity A { id: Int @primary; } "
                + "create entity B { id: Int @primary; a: A; other: A?; up: B?; } "
                + "create entity C { id: Int @primary; a: A?; }",
            "sql { INSERT INTO app.a VALUES (1); INSERT INTO app.b VALUES (2, 1, 1, 2); INSERT INTO app.c VALUES (3, 1) }",
            "alter entity C { keep a; }",
            "declare { alter entity A { alter id: Int @primary; } } run {}",
            "alter entity B { alter id: Int @min(0) @primary; }"
        );
    }

    [Test]
    public async Task Modules_move_and_are_renamed_kept_restored_and_dropped()
    {
        await using var database = await AppliesAsync(
            "create module app; create entity A { id: Int @primary; x: Int? @unique; } create entity B { id: Int @primary; a: A?; }",
            "sql { INSERT INTO app.a VALUES (1, 2); INSERT INTO app.b VALUES (3, 1) }",
            "rename module app to core;",
            "alter module core @schema(\"one\");",
            "keep entity core.B; keep entity core.A; keep module core;",
            "restore module core; restore entity A; restore entity B;",
            "alter module core { remove @schema; }",
            "create module other; create entity other.A { id: Int @primary; }",
            "drop entity other.A; drop module other;",
            "rename entity core.A to core.C;"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT b.id, c.x FROM core.b JOIN core.c ON c.id = b.a_id"
                )
            )
            .IsEquivalentTo(["3|2"]);
    }

    [Test]
    public async Task An_entity_changes_module_beside_one_of_its_name()
    {
        await AppliesAsync(
            "create module m; create entity m.A { id: Int @primary; } create module n; create entity n.A { id: Int @primary; }",
            "rename entity m.A to n.B;"
        );
    }

    [Test]
    public async Task Constraints_are_added_renamed_and_removed()
    {
        await AppliesAsync(
            Shop,
            Rows,
            """
            alter entity Order {
              remove @unique(customer, total);
              add @unique(total, name: "one_total");
              add @check(total >= 0, name: "positive");
            }
            """,
            """
            alter entity Order {
              remove @check(name: "positive");
              add @check(total >= 0, name: "not_negative");
              remove constraint "one_total";
              remove constraint "was_never_there";
              remove constraint "order_check";
            }
            alter entity Customer { alter mail: String; alter notes: String? @unique; }
            """
        );
    }

    [Test]
    public async Task Of_two_unique_over_one_column_the_one_that_stays_takes_the_name()
    {
        await AppliesAsync(
            "create module app; create entity A { id: Int @primary; x: Int @unique(name: \"first\") @unique(name: \"second\"); }",
            "alter entity A { remove @unique(x, name: \"second\"); add @unique(x, name: \"third\"); }",
            "alter entity A { remove @unique(x, name: \"first\"); }",
            "alter entity A { remove @unique(x, name: \"third\"); }"
        );
    }

    [Test]
    public async Task A_widened_type_and_a_changed_default_give_what_a_new_table_has()
    {
        await AppliesAsync(
            "create module app; create entity A { id: Int @primary @generated; m: Int @default(1); b: Short? @default(2); "
                + "c: Int @min(0); d: Char; e: Float?; f: String @default(\"x\"); }",
            "sql { INSERT INTO app.a (c, d) VALUES (1, 'z') }",
            "alter entity A { alter id: Long @primary @generated; alter m: Decimal @default(1); alter b: Long? @default(3); "
                + "alter c: Long @min(0); alter d: String; alter e: Double? @default(1.5); alter f: String; }"
        );
    }

    [Test]
    public async Task A_drop_takes_the_data_and_asks_to_be_allowed()
    {
        var directory = Directory(
            Shop,
            Rows,
            "alter entity Order { drop customer; }\ndrop entity Customer;"
        );

        await using var database = await AppliedDatabase.CreateAsync();

        var applier = new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        );

        var refused = await applier.ApplyAsync(directory);

        await Assert.That(refused.Refusal!.Code).IsEqualTo("ORM245");
        await Assert.That(refused.Refusal.Message).Contains("customer_id");

        var allowed = await applier.ApplyAsync(directory, allowDestructive: true);

        await Assert.That(allowed.Refusal).IsNull();
        await ShouldHoldAsync(directory, database.ConnectionString);
    }

    [Test]
    public async Task A_change_without_sql_is_named_by_its_file_and_line()
    {
        var directory = Directory(
            "create module app; create entity A { id: Int @primary @generated; x: Int; }",
            "alter entity A { alter id: Int @primary; }",
            "alter entity A { add @unique(x); }\nalter entity A { remove @primary(id); add @primary(x); }",
            "declare { alter entity A { alter x: Int; } } run { sqlite::sql { SELECT 1 } }"
        );

        var refusals = directory.InFileOrder.Migrations.Select(x => x.Unwritable?.Code).ToList();

        await Assert.That(refusals).IsEquivalentTo([null, "ORM243", "ORM243", "ORM243"]);

        await Assert
            .That(directory.InFileOrder.Migrations[1].Unwritable!.Message)
            .Contains("0002_m2: line 1");
    }

    [Test]
    public async Task A_change_of_key_is_written_by_hand()
    {
        var directory = Directory(
            "create module app; create entity A { id: Int @primary; x: Int; }",
            "alter entity A { add @unique(x); }\nalter entity A { remove @primary(id); add @primary(x); }"
        );

        await Assert.That(directory.InFileOrder.Migrations[1].Unwritable!.Code).IsEqualTo("ORM243");
    }

    [Test]
    public async Task A_key_that_a_declare_drops_is_forgotten()
    {
        await using var database = await AppliesAsync(
            "create module app; create entity A { id: Int @primary; } create entity B { id: Int @primary; a: A?; }",
            "declare { drop entity app.B; } run { postgres::sql { DROP TABLE app.b } }",
            "alter entity app.A { add x: Int?; }"
        );
    }

    [Test]
    public async Task A_key_that_a_declare_renames_is_not_dropped_by_what_follows()
    {
        // The SQL written by hand renames the column alone, so that its key keeps the older name.
        var directory = Directory(
            "create module app; create entity A { id: Int @primary; } create entity B { id: Int @primary; owner: A?; }",
            "declare { alter entity app.B { rename owner to author; } } run { postgres::sql { "
                + "ALTER TABLE app.b RENAME COLUMN owner_id TO author_id } }",
            "alter entity app.A { add x: Int?; }"
        );

        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        ).ApplyAsync(directory);

        await Assert.That(report.Refusal?.Message).IsNull();

        var catalog = await DatabaseCatalog.OfChangedPostgreSqlAsync(database.ConnectionString);

        await Assert.That(catalog.Any(x => x.Contains("b_owner_id_fkey"))).IsTrue();
    }

    [Test]
    public async Task A_key_that_becomes_a_reference_to_its_own_entity_just_before_a_drop_is_read()
    {
        // The entity has no key at that point, which its own reference cannot be typed by.
        var directory = Directory(
            "create module app; create entity B { id: Int @primary; }",
            "create entity app.D { id: Int @primary; }",
            "alter entity app.D { alter id: D?; }\ndrop entity app.D;"
        );

        await Assert.That(directory.InFileOrder.Migrations[2].Unwritable!.Code).IsEqualTo("ORM243");
    }

    [Test]
    public async Task A_check_that_no_longer_types_just_before_a_drop_is_read()
    {
        // Bit operations are of whole numbers, so the check does not type once the column is a Decimal.
        await using var database = await AppliesAsync(
            "create module app; create entity A { id: Int @primary; x: Int; }",
            "alter entity app.A { add @check((x & 1) == 0, name: \"y\"); }",
            "alter entity app.A { alter x: Decimal; }\ndrop entity app.A;"
        );
    }

    [Test]
    public async Task A_table_leaves_its_name_to_move_to_where_an_index_has_it()
    {
        await using var database = await AppliesAsync(
            "create module m; create module n;",
            "create entity n.C { id: Int @primary; x: Int? @unique(name: \"a\"); } create entity m.A { id: Int @primary; }",
            "rename entity m.A to n.D;"
        );
    }

    [Test]
    public async Task An_entity_created_without_a_member_gets_it_later_in_its_file()
    {
        await using var database = await AppliesAsync(
            "create module app;",
            "create entity app.D { }\nalter entity app.D { add a: String = \"7\"; }"
        );
    }

    [Test]
    public async Task A_table_moves_with_its_index_to_where_a_table_still_has_that_name()
    {
        await using var database = await AppliesAsync(
            "create module m; create module o;",
            "create entity o.C { id: Int @primary; x: Int? @unique(name: \"b\"); } create entity m.B { id: Int @primary; }",
            "rename entity o.C to m.A;\nrename entity m.B to m.C;"
        );
    }

    [Test]
    public async Task A_declare_that_drops_and_adds_one_name_destroys_and_one_that_renames_does_not()
    {
        var directory = Directory(
            "create module app; create entity C { id: Int @primary; x: Int?; y: Int?; z: Int?; }",
            "declare { alter entity app.C { drop x; add x: String?; rename y to w; drop z; } } "
                + "run { postgres::sql { SELECT 1 } }"
        );

        await Assert
            .That(directory.Sequence.Migrations[1].Drops)
            .IsEquivalentTo(["column \"app\".\"c\".\"x\"", "column \"app\".\"c\".\"z\""]);
    }

    [Test]
    public async Task A_drop_is_found_in_an_entity_that_a_declare_renames_twice()
    {
        var directory = Directory(
            "create module app; create entity C { id: Int @primary; x: Int?; }",
            "declare { rename entity app.C to app.D; alter entity app.D { drop x; add x: String?; } "
                + "rename entity app.D to app.E; } run { postgres::sql { SELECT 1 } }"
        );

        await Assert
            .That(directory.Sequence.Migrations[1].Drops)
            .IsEquivalentTo(["column \"app\".\"c\".\"x\""]);
    }

    // The replay holds a file to the rules of a schema at its end alone: what no database takes, and a later statement
    // drops, is not to run.
    [Test]
    [Arguments("create entity app.X { id: Int @primary; a: Int @primary; }")]
    [Arguments("create @primary(id, a) entity app.X { id: Int @primary; a: Int; }")]
    [Arguments(
        "create @unique(a, name: \"u\") @unique(b, name: \"u\") entity app.X { id: Int @primary; a: Int; b: Int; }"
    )]
    public async Task A_table_that_no_database_takes_and_is_dropped_runs_nothing(string created)
    {
        await using var database = await AppliesAsync(
            "create module app;",
            $"{created}\ndrop entity app.X;"
        );
    }

    private static async Task ShouldHoldAsync(PreparedDirectory directory, string connectionString)
    {
        var final = directory.InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, connectionString))
            .IsEqualTo(string.Empty);
    }

    // Applies each file to an empty database, and holds what it then has to the schema.
    private static async Task<AppliedDatabase> AppliesAsync(params string[] texts)
    {
        var directory = Directory(texts);
        var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        ).ApplyAsync(directory, allowDestructive: true);

        await Assert.That(report.Refusal?.Message).IsNull();
        await ShouldHoldAsync(directory, database.ConnectionString);

        return database;
    }
}
