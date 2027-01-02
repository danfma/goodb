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

/// <summary>048: the tables of collections through migrations, on PostgreSQL, over rows that stay.</summary>
public sealed class CollectionTableMigrationConformanceTests
{
    private const string OwnerOfAShop = """
        create module app

        create entity Shop { id: Int @primary }

        create entity Order {
          shop: Shop
          id: Int
          lines: List<String>(table: "order_line")

          rules { primary(shop, id) }
        }
        """;

    private const string RunOfTheKey =
        "postgres::sql { ALTER TABLE app.order_line ADD CONSTRAINT order_line_order_shop_id_fkey "
        + "FOREIGN KEY (order_shop_id) REFERENCES app.shop (id); }";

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
        sql {
          INSERT INTO shop.product (id) VALUES (1), (2);
          INSERT INTO shop.product_titles (product_id, key, value) VALUES (1, 'en', 'a'), (2, 'pt', 'b');
          INSERT INTO shop.product_marks (product_id, position, value) VALUES (1, 0, 7);
          INSERT INTO shop.product_places (product_id, value) VALUES (1, 'x');
        }
        """;

    internal const string PolicedOwner = """
        create module app

        create session tenant_id: Uuid

        create entity Customer {
          tenant_id: Uuid @default(session.tenant_id)
          id: Int
          addresses: List<record { street: String; zip: String? }>(table: "customer_addresses")

          rules {
            primary(tenant_id, id)
            postgres::policy(tenant_id == session.tenant_id)
          }
        }
        """;

    // The one of docs/guides/migrations.md, "A Collection That Becomes An Entity".
    internal const string CollectionAsEntity = """
        module app

        declare {
          alter entity Customer { drop addresses }

          create @table("customer_addresses") entity Address {
            tenant_id: Uuid @column("customer_tenant_id")
            customer: Customer by (tenant_id shared, id) @when_deleted(delete)
            position: Int
            street: String
            zip: String?

            rules {
              primary(tenant_id, customer, position)
            }
          }
        } run {}

        postgres::sql { DROP POLICY customer_addresses_policy ON app.customer_addresses; }

        alter entity Address {
          alter tenant_id: Uuid @column("customer_tenant_id") @default(session.tenant_id)
          add postgres::policy(tenant_id == session.tenant_id)
          add postgres::policy(true, to: "pg_monitor", for: "select")
        }
        """;

    // #417: no row is copied, the policy of the owner gives its place to those of the entity, and nothing is left to say.
    [Test]
    public async Task A_collection_becomes_an_entity_over_its_table_with_policies_of_its_own()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(PolicedOwner));

        await database.ExecuteAsync(
            """
            INSERT INTO app.customer (tenant_id, id) VALUES
              ('11111111-1111-1111-1111-111111111111', 1), ('22222222-2222-2222-2222-222222222222', 1);
            INSERT INTO app.customer_addresses (customer_tenant_id, customer_id, position, street) VALUES
              ('11111111-1111-1111-1111-111111111111', 1, 0, 's'), ('22222222-2222-2222-2222-222222222222', 1, 0, 'u');
            GRANT USAGE ON SCHEMA app TO PUBLIC;
            GRANT SELECT ON ALL TABLES IN SCHEMA app TO PUBLIC;
            """
        );

        const string table = "SELECT 'app.customer_addresses'::regclass::oid::text";
        var before = await database.RowsAsync(table);
        var directory = Directory(PolicedOwner, CollectionAsEntity);

        var asked = await applier.ApplyAsync(directory);
        var report = await applier.ApplyAsync(directory, allowDestructive: true);

        await Assert.That(asked.Refusal?.Code).IsEqualTo("ORM245");
        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes).IsEmpty();
        await Assert.That(await database.RowsAsync(table)).IsEquivalentTo(before);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT customer_id, position, street FROM app.customer_addresses ORDER BY street"
                )
            )
            .IsEquivalentTo(["1|0|s", "1|0|u"]);

        var status = await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Warnings).IsEmpty();

        var seen = await database.RunWithPsqlAsync(
            """
            SET ROLE pg_read_all_stats; SET app.tenant_id = '11111111-1111-1111-1111-111111111111';
            DO $$ BEGIN RAISE NOTICE 'tenant %', (SELECT string_agg(street, ',' ORDER BY street) FROM app.customer_addresses); END $$;
            RESET ROLE; SET ROLE pg_monitor; RESET app.tenant_id;
            DO $$ BEGIN RAISE NOTICE 'role %', (SELECT string_agg(street, ',' ORDER BY street) FROM app.customer_addresses); END $$;
            """,
            stopsAtAnError: true
        );

        await Assert.That(seen).Contains("tenant s\n").And.Contains("role s,u");
    }

    // #417: what the guide says of an entity without a policy. Row level security outlives the policy that is dropped by hand,
    // and then every role but the owner of the table reads no row, with no error. The status warns of it (#465).
    [Test]
    [Arguments("", "0")]
    [Arguments("ALTER TABLE app.customer_addresses DISABLE ROW LEVEL SECURITY;", "2")]
    public async Task An_entity_without_a_policy_over_the_table_needs_row_level_security_off(
        string besideTheDrop,
        string rowsRead
    )
    {
        const string dropped = "DROP POLICY customer_addresses_policy ON app.customer_addresses;";

        var becomes =
            CollectionAsEntity[..CollectionAsEntity.IndexOf(dropped, StringComparison.Ordinal)]
            + $"{dropped} {besideTheDrop} }}";

        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(PolicedOwner));

        await database.ExecuteAsync(
            """
            INSERT INTO app.customer (tenant_id, id) VALUES ('11111111-1111-1111-1111-111111111111', 1);
            INSERT INTO app.customer_addresses (customer_tenant_id, customer_id, position, street) VALUES
              ('11111111-1111-1111-1111-111111111111', 1, 0, 's'), ('11111111-1111-1111-1111-111111111111', 1, 1, 'u');
            GRANT USAGE ON SCHEMA app TO PUBLIC;
            GRANT SELECT ON ALL TABLES IN SCHEMA app TO PUBLIC;
            """
        );

        var directory = Directory(PolicedOwner, becomes);
        var report = await applier.ApplyAsync(directory, allowDestructive: true);

        var status = await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        var seen = await database.RunWithPsqlAsync(
            """
            SET ROLE pg_read_all_stats; SET app.tenant_id = '11111111-1111-1111-1111-111111111111';
            DO $$ BEGIN RAISE NOTICE 'rows %', (SELECT count(*) FROM app.customer_addresses); END $$;
            """,
            stopsAtAnError: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Warnings).Count().IsEqualTo(besideTheDrop.Length == 0 ? 1 : 0);

        await Assert
            .That(status.Warnings)
            .All(x =>
                x.StartsWith(
                    "Table \"app\".\"customer_addresses\" has row level security enabled and no policy",
                    StringComparison.Ordinal
                )
            );

        await Assert.That(seen).Contains($"rows {rowsRead}\n");
    }

    // #473: the table of a collection refers to its owner alone, so a reference as the tenant needs a key that nothing makes.
    [Test]
    [Arguments("", false)]
    [Arguments(RunOfTheKey, true)]
    public async Task A_reference_as_the_tenant_of_the_entity_needs_its_foreign_key_in_the_run(
        string run,
        bool isWhole
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(OwnerOfAShop));

        await database.ExecuteAsync(
            """
            INSERT INTO app.shop (id) VALUES (1);
            INSERT INTO app."order" (shop_id, id) VALUES (1, 7);
            INSERT INTO app.order_line (order_shop_id, order_id, position, value) VALUES (1, 7, 0, 'a');
            """
        );

        var directory = Directory(OwnerOfAShop, LineAsEntity(run));
        var report = await applier.ApplyAsync(directory, allowDestructive: true);

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(report.Notes.Any(x => x.Contains("order_line_order_shop_id_fkey")))
            .IsEqualTo(!isWhole);

        var status = await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert
            .That(status.Standing)
            .IsEqualTo(isWhole ? Standing.UpToDate : Standing.Diverged);

        await Assert
            .That(status.Divergences.Select(x => x.Code))
            .IsEquivalentTo(!isWhole ? ["ORM645"] : Array.Empty<string>());

        await Assert
            .That(await database.RowsAsync("SELECT value FROM app.order_line"))
            .IsEquivalentTo(["a"]);
    }

    // SQLite adds no foreign key to a table, so the 'run' writes the table again there.
    [Test]
    public async Task On_SQLite_the_run_writes_the_table_again_with_the_foreign_key()
    {
        const string again = """
            sqlite::sql {
              CREATE TABLE "order_line_new" (
                "order_shop_id" INTEGER NOT NULL,
                "order_id" INTEGER NOT NULL,
                "position" INTEGER NOT NULL,
                "value" TEXT NOT NULL,
                PRIMARY KEY ("order_shop_id", "order_id", "position"),
                FOREIGN KEY ("order_shop_id") REFERENCES "app.shop" ("id"),
                FOREIGN KEY ("order_shop_id", "order_id") REFERENCES "app.order" ("shop_id", "id") ON DELETE CASCADE
              );
              INSERT INTO "order_line_new" SELECT "order_shop_id", "order_id", "position", "value" FROM "order_line";
              DROP TABLE "order_line";
              ALTER TABLE "order_line_new" RENAME TO "order_line";
            }
            """;

        foreach (
            var (run, standing) in new[] { ("", Standing.Diverged), (again, Standing.UpToDate) }
        )
        {
            await using var database = SqliteAppliedDatabase.Create();
            await database.ApplyAsync(SqliteDirectory(OwnerOfAShop));

            await database.ExecuteAsync(
                """
                INSERT INTO "app.shop" (id) VALUES (1);
                INSERT INTO "app.order" (shop_id, id) VALUES (1, 7);
                INSERT INTO "order_line" (order_shop_id, order_id, position, value) VALUES (1, 7, 0, 'a');
                """
            );

            var directory = SqliteDirectory(OwnerOfAShop, LineAsEntity(run));
            var report = await database.ApplyAsync(directory);

            await Assert.That(report.Refusal?.Message).IsNull();

            var status = await new MigrationStatusReader(
                directory.Directory,
                SqliteMigrationDatabase.Instance
            ).ReadAsync(database.DataSource, project: null);

            await Assert.That(status.Standing).IsEqualTo(standing);

            await Assert
                .That(await database.RowsAsync("SELECT value FROM \"order_line\""))
                .IsEquivalentTo(["a"]);
        }
    }

    [Test]
    public async Task Names_of_a_table_and_of_its_columns_change_and_the_rows_stay()
    {
        await using var database = await AppliesAsync(
            Shop,
            Rows,
            """
            alter entity Product {
              alter titles: Map<String, String>(table: "titles", owner: "prod", key: "locale", value: "text")
              alter marks: List<Long>(table: "product_marks", index: "seq")
              rename places to sites
            }
            """
        );

        await Assert
            .That(await database.RowsAsync("SELECT prod, locale, text FROM shop.titles ORDER BY 1"))
            .IsEquivalentTo(["1|en|a", "2|pt|b"]);

        await Assert
            .That(await database.RowsAsync("SELECT product_id, seq, value FROM shop.product_marks"))
            .IsEquivalentTo(["1|0|7"]);
    }

    [Test]
    public async Task A_renamed_owner_keeps_the_rows_of_its_collections()
    {
        await using var database = await AppliesAsync(
            Shop,
            Rows,
            "rename entity shop.Product to shop.Article"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT article_id, key FROM shop.product_titles ORDER BY 1"
                )
            )
            .IsEquivalentTo(["1|en", "2|pt"]);
    }

    [Test]
    public async Task A_dropped_collection_takes_its_table_and_only_as_asked()
    {
        var directory = Directory(Shop, Rows, "alter entity Product { drop titles }");
        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");

        var refused = await applier.ApplyAsync(directory, allowDestructive: false);

        await Assert.That(refused.Refusal?.Message).Contains("product_titles");

        var report = await applier.ApplyAsync(directory, allowDestructive: true);

        await Assert.That(report.Refusal?.Message).IsNull();
        await ShouldHoldAsync(directory, database.ConnectionString);
    }

    [Test]
    public async Task A_member_that_leaves_a_record_goes_only_as_asked()
    {
        var directory = Directory(
            "create module shop; create entity Customer { id: Int @primary; "
                + "a: List<record { street: String; old: String? }>(table: \"a\") }",
            "alter entity Customer { alter a: List<record { street: String }>(table: \"a\") }"
        );

        await using var database = await AppliedDatabase.CreateAsync();

        var refused = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            directory,
            allowDestructive: false
        );

        await Assert.That(refused.Refusal?.Message).Contains("old");
    }

    [Test]
    public async Task The_tables_go_with_a_dropped_owner()
    {
        await using var database = await AppliesAsync(Shop, Rows, "drop entity shop.Product");

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT table_name FROM information_schema.tables WHERE table_schema = 'shop'"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task The_tables_of_a_kept_owner_stay_and_come_back_with_it()
    {
        await using var database = await AppliesAsync(
            Shop,
            Rows,
            "keep entity shop.Product",
            "restore entity shop.Product"
        );

        await Assert
            .That(await database.RowsAsync("SELECT count(*) FROM shop.product_titles"))
            .IsEquivalentTo(["2"]);
    }

    [Test]
    public async Task The_members_of_a_record_are_added_dropped_and_widened_over_rows()
    {
        await using var database = await AppliesAsync(
            """
            create module shop
            create entity Customer {
              id: Int @primary
              addresses: List<record { street: String @max_length(10); number: Int; old: String? }>(table: "addresses")
            }
            """,
            """
            sql {
              INSERT INTO shop.customer (id) VALUES (1);
              INSERT INTO shop.addresses (customer_id, position, street, number, old) VALUES (1, 0, 's', 2, 'o');
            }
            """,
            """
            alter entity Customer {
              alter addresses: List<record { street: String @max_length(20); number: Long; zip: String? }>(table: "addresses")
            }
            """
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT customer_id, street, number, zip FROM shop.addresses"
                )
            )
            .IsEquivalentTo(["1|s|2|"]);
    }

    // What `create` suggests for it: the column is the same, so nothing runs over the rows.
    [Test]
    public async Task A_member_of_a_struct_is_renamed_over_its_column_and_keeps_its_values()
    {
        await using var database = await AppliesAsync(
            """
            create module shop
            create entity Box { id: Int @primary; sides: List<record { lo: Int; tag: String @max_length(3) }>(table: "box_sides") }
            """,
            """
            sql {
              INSERT INTO shop.box (id) VALUES (1);
              INSERT INTO shop.box_sides (box_id, position, lo, tag) VALUES (1, 0, 7, 'abc');
            }
            """,
            """
            declare {
              alter entity Box { alter sides: List<record { low: Int @column("lo"); mark: String @column("tag") @max_length(3) }>(table: "box_sides") }
            } run { sql { SELECT 1 } }
            """,
            """
            alter entity Box {
              alter sides: List<record { low: Long @column("lo"); mark: String @column("tag") @max_length(3) }>(table: "box_sides")
            }
            """
        );

        await Assert
            .That(await database.RowsAsync("SELECT box_id, position, lo, tag FROM shop.box_sides"))
            .IsEquivalentTo(["1|0|7|abc"]);
    }

    [Test]
    [Arguments("alter titles: Set<String>(table: \"product_titles\");", "is a Map")]
    [Arguments("alter titles: Map<Int, String>(table: \"product_titles\");", "widen")]
    [Arguments("alter marks: List<String>(table: \"product_marks\");", "widen")]
    [Arguments("alter titles: Map<String, String>;", "a column and a table")]
    [Arguments("keep titles;", "drop titles")]
    public async Task A_change_that_would_move_data_is_refused(string change, string reason)
    {
        await Assert
            .That(() => Directory(Shop, $"alter entity Product {{ {change} }}"))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(reason);
    }

    // What ORM418 says to do, over rows that have to arrive.
    [Test]
    public async Task A_column_moves_to_a_table_and_back_by_hand()
    {
        await using var database = await AppliesAsync(
            "create module app; create entity Item { id: Int @primary; tags: Set<String> }",
            "sql { INSERT INTO app.item (id, tags) VALUES (1, ARRAY['a', 'b']) }",
            """
            alter entity Item { add moved: Set<String>(table: "item_tags") }
            postgres::sql { INSERT INTO app.item_tags (item_id, value) SELECT id, unnest(tags) FROM app.item }
            alter entity Item { drop tags }
            alter entity Item { rename moved to tags }
            """,
            """
            alter entity Item { add back: Set<String> }
            postgres::sql {
              UPDATE app.item i SET back = ARRAY(SELECT value FROM app.item_tags t WHERE t.item_id = i.id ORDER BY value)
            }
            alter entity Item { drop tags }
            alter entity Item { rename back to tags }
            """
        );

        await Assert
            .That(await database.RowsAsync("SELECT id, tags::text FROM app.item"))
            .IsEquivalentTo(["1|{a,b}"]);
    }

    [Test]
    [Arguments("value text NOT NULL", null)]
    [Arguments("label text NOT NULL", "column \"value\" of \"shop\".\"product_places\"")]
    public async Task A_baseline_checks_the_tables_of_the_collections(string value, string? problem)
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA shop; "
                + "CREATE TABLE shop.product (id integer CONSTRAINT product_pkey PRIMARY KEY); "
                + $"CREATE TABLE shop.product_places (product_id integer NOT NULL, {value}, "
                + "CONSTRAINT product_places_pkey PRIMARY KEY (product_id), "
                + "CONSTRAINT product_places_product_id_fkey FOREIGN KEY (product_id) "
                + "REFERENCES shop.product (id) ON DELETE CASCADE)"
        );

        var directory = Directory(
            """
            create module shop
            create entity Product { id: Int @primary; places: Set<String>(table: "product_places") }
            """
        );

        var report = await new MigrationRecorder(
            directory,
            database.DataSource,
            "1"
        ).BaselineAsync();

        if (problem is null)
        {
            await Assert.That(report.Refusal?.Message).IsNull();
        }
        else
        {
            await Assert.That(report.Refusal?.Message).Contains(problem);
        }
    }

    [Test]
    public async Task A_baseline_tells_of_a_foreign_key_that_does_not_cascade()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA shop; "
                + "CREATE TABLE shop.product (id integer CONSTRAINT product_pkey PRIMARY KEY); "
                + "CREATE TABLE shop.product_places (product_id integer NOT NULL, value text NOT NULL, "
                + "CONSTRAINT product_places_pkey PRIMARY KEY (product_id, value), "
                + "CONSTRAINT product_places_product_id_fkey FOREIGN KEY (product_id) REFERENCES shop.product (id))"
        );

        var directory = Directory(
            """
            create module shop
            create entity Product { id: Int @primary; places: Set<String>(table: "product_places") }
            """
        );

        var report = await new MigrationRecorder(
            directory,
            database.DataSource,
            "1"
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(string.Join('\n', report.Notes)).Contains("CASCADE");
    }

    private static async Task ShouldHoldAsync(PreparedDirectory directory, string connectionString)
    {
        var final = directory.InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, connectionString))
            .IsEqualTo(string.Empty);
    }

    private static async Task<AppliedDatabase> AppliesAsync(params string[] texts)
    {
        var directory = Directory(texts);
        var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            directory,
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await ShouldHoldAsync(directory, database.ConnectionString);

        return database;
    }

    private static string LineAsEntity(string run) =>
        $$"""
            module app

            declare {
              alter entity Order { drop lines }

              create @table("order_line") entity Line {
                shop: Shop @column("order_shop_id")
                order: Order by (shop shared, id) @when_deleted(delete)
                position: Int
                value: String

                rules { primary(shop, order, position) }
              }
            } run { {{run}} }
            """;
}
