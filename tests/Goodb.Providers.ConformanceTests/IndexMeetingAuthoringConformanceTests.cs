using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The migrations of indexes (063) beside names across modules (049) and defaults of functions (066).</summary>
public sealed class IndexMeetingAuthoringConformanceTests
{
    private const string Templates = """
        module shared;
        trait Coded { code: String; retired_at: Int?; rules { unique(code, where: retired_at is null); } }
        abstract entity Issued extending Coded { issued_at: Int; rules { index(issued_at desc); } }
        """;

    private const string Apart = """
        module apart;
        entity Voucher extending shared.Issued { id: Int @primary; }
        """;

    private const string External = """
        module other;
        external entity Coupon { id: Int @primary; code: String; deleted_at: Int?; rules { unique(code, where: deleted_at is null); } }
        """;

    private const string Adopted = """
        module other;
        entity Coupon { id: Int @primary; code: String; deleted_at: Int?; seen_at: Int?; rules { unique(code, where: deleted_at is null); unique(seen_at, where: deleted_at is null); index(code, id); index(code, id); } }
        """;

    private const string Defaulted = """
        module shop;
        function shout(value: String): String = postgres::"pg_catalog.upper", sqlite::"upper";
        entity Item { id: Int @primary; }
        """;

    private const string Indexed = """
        module shop;
        function shout(value: String): String = postgres::"pg_catalog.upper", sqlite::"upper";
        entity Item { id: Int @primary; code: String @default(shout("abc")) @length(2, 5); rules { unique(code, where: code != "ABC"); index(code, id); } }
        """;

    private const string Rows = " (id) VALUES (1), (2)";

    [Test]
    public async Task Create_writes_the_indexes_of_a_template_of_another_module_once()
    {
        var first = Plan([Templates, Apart]).Text;
        var second = Plan([Templates, Apart], first).Text;

        await Assert.That(first).Contains("index(issued_at desc);");
        await Assert.That(first).Contains("unique(code, where: retired_at is null);");
        await Assert.That(second).DoesNotContain("entity");

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var report = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            Directory(("m1", first))
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await sqlite.AppliesAsync(first);

        var names = await postgres.RowsAsync(
            "SELECT indexname FROM pg_indexes WHERE schemaname = 'apart' ORDER BY indexname"
        );

        await Assert
            .That(string.Join(", ", names))
            .IsEqualTo("voucher_code_key, voucher_issued_at_idx, voucher_pkey");
    }

    [Test]
    public async Task Create_writes_the_partial_unique_index_of_an_external_entity_and_nothing_makes_it()
    {
        var first = Plan([External]).Text;
        var second = Plan([External], first).Text;

        await Assert.That(first).Contains("external");
        await Assert.That(first).Contains("unique(code, where: deleted_at is null);");
        await Assert.That(second).DoesNotContain("entity");

        const string table =
            "(id integer PRIMARY KEY, code varchar(80) NOT NULL, deleted_at integer)";

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await postgres.ExecuteAsync($"CREATE SCHEMA other; CREATE TABLE other.coupon {table}");

        await sqlite.ExecuteAsync(
            "CREATE TABLE \"other.coupon\" (\"id\" INTEGER NOT NULL PRIMARY KEY, \"code\" VARCHAR(80) NOT NULL, "
                + "\"deleted_at\" INTEGER)"
        );

        var report = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            Directory(("m1", first))
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await sqlite.AppliesAsync(first);

        await Assert
            .That(
                await postgres.RowsAsync(
                    "SELECT indexname FROM pg_indexes WHERE schemaname = 'other' AND indexname <> 'coupon_pkey'"
                )
            )
            .IsEmpty();

        await Assert
            .That(
                await sqlite.RowsAsync(
                    "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'other.coupon'"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task Create_writes_an_external_entity_again_when_only_its_partial_unique_index_changes()
    {
        var without = External.Replace(
            " rules { unique(code, where: deleted_at is null); }",
            string.Empty
        );
        var other = External.Replace("deleted_at is null", "deleted_at is not null");
        var first = Plan([without]).Text;
        var added = Plan([External], first).Text;
        var changed = Plan([other], first, added).Text;
        var removed = Plan([without], first, added, changed).Text;

        await Assert.That(added).Contains("external entity Coupon");
        await Assert.That(added).Contains("unique(code, where: deleted_at is null);");

        await Assert.That(changed).Contains("external entity Coupon");
        await Assert.That(changed).Contains("unique(code, where: deleted_at is not null);");

        await Assert.That(removed).Contains("external entity Coupon");
        await Assert.That(removed).DoesNotContain("unique(");

        await Assert
            .That(Plan([without], first, added, changed, removed).Text)
            .DoesNotContain("entity");
    }

    // 'adopt' makes nothing: what the external declaration did not say the table has is added after it.
    [Test]
    public async Task Adopt_keeps_the_partial_unique_index_the_table_has_and_the_new_ones_are_made()
    {
        var first = Plan([External]).Text;
        var second = Plan([Adopted], first).Text;

        await Assert.That(second).Contains("add unique(seen_at, where: deleted_at is null);");
        await Assert.That(second).Contains("add index(code, id);");
        await Assert.That(second).DoesNotContain("index(code, id); }");
        await Assert.That(second).Contains("may not satisfy");
        await Assert.That(Plan([Adopted], first, second).Text).DoesNotContain("entity");

        const string columns = "code varchar(80) NOT NULL, deleted_at integer, seen_at integer)";

        const string had = "(code) WHERE deleted_at IS NULL";

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        await postgres.ExecuteAsync(
            "CREATE SCHEMA other; CREATE TABLE other.coupon (id integer PRIMARY KEY, "
                + columns
                + "; CREATE UNIQUE INDEX coupon_code_key ON other.coupon "
                + had
        );

        await sqlite.ExecuteAsync(
            "CREATE TABLE \"other.coupon\" (id INTEGER NOT NULL PRIMARY KEY, "
                + columns
                + "; CREATE UNIQUE INDEX \"other.coupon_code_key\" ON \"other.coupon\" "
                + had
        );

        await Apply(postgres, ("m1", first), ("m2", second));
        await sqlite.AppliesAsync(first, second);

        await Assert
            .That(
                string.Join(
                    ", ",
                    await postgres.RowsAsync(
                        "SELECT indexname FROM pg_indexes WHERE schemaname = 'other' ORDER BY indexname"
                    )
                )
            )
            .IsEqualTo("coupon_code_id_idx, coupon_code_key, coupon_pkey, coupon_seen_at_key");

        await Assert
            .That(
                string.Join(
                    ", ",
                    await sqlite.RowsAsync(
                        "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'other.coupon' ORDER BY name"
                    )
                )
            )
            .IsEqualTo("other.coupon_code_id_idx, other.coupon_code_key, other.coupon_seen_at_key");
    }

    [Test]
    public async Task A_member_with_a_default_and_a_length_is_added_with_its_indexes_over_rows()
    {
        var first = Plan([Defaulted]).Text;
        var second = Plan([Indexed], first).Text;

        await Assert.That(second).Contains("add index(code, id);");
        await Assert.That(Plan([Indexed], first, second).Text).DoesNotContain("entity");

        // The rows get one value each, which the index over those that are not 'ABC' does not take.
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        await Apply(postgres, ("m1", first));
        await sqlite.AppliesAsync(first);
        await postgres.ExecuteAsync("INSERT INTO shop.item" + Rows);
        await sqlite.ExecuteAsync("INSERT INTO \"shop.item\"" + Rows);

        await Apply(postgres, ("m1", first), ("m2", second));
        await sqlite.AppliesAsync(first, second);

        var expected = "1 ABC, 2 ABC";

        await Assert
            .That(
                string.Join(
                    ", ",
                    await postgres.RowsAsync("SELECT id || ' ' || code FROM shop.item ORDER BY id")
                )
            )
            .IsEqualTo(expected);

        await Assert
            .That(
                string.Join(
                    ", ",
                    await sqlite.RowsAsync(
                        "SELECT id || ' ' || code FROM \"shop.item\" ORDER BY id"
                    )
                )
            )
            .IsEqualTo(expected);

        await Assert
            .That(
                string.Join(
                    ", ",
                    await sqlite.RowsAsync(
                        "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'shop.item' ORDER BY name"
                    )
                )
            )
            .IsEqualTo("shop.item_code_id_idx, shop.item_code_key");

        // The index of PostgreSQL and of SQLite takes the rows of another code alone.
        await Assert
            .That(async () =>
                await postgres.ExecuteAsync(
                    "INSERT INTO shop.item (id, code) VALUES (3, 'XY'), (4, 'XY')"
                )
            )
            .Throws<Exception>();

        await Assert
            .That(async () =>
                await sqlite.ExecuteAsync(
                    "INSERT INTO \"shop.item\" (id, code) VALUES (3, 'XY'), (4, 'XY')"
                )
            )
            .Throws<Exception>();
    }

    private static async Task Apply(
        AppliedDatabase database,
        params (string Name, string Text)[] migrations
    )
    {
        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(migrations)
        );

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    private static MigrationPlan Plan(string[] schemas, params string[] migrations)
    {
        var state =
            migrations.Length == 0
                ? SchemaState.Empty
                : MigrationReplay
                    .Run(
                        [
                            .. migrations.Select(
                                (x, i) => MigrationParser.Parse($"migrations/{i + 1:D4}_m.goml", x)
                            ),
                        ],
                        NamingConvention.SnakeCase
                    )
                    .Final;

        var declared = DeclaredSchema.Read(
            [.. schemas.Select((x, i) => new SchemaSource($"schema/{i}.goql", x, "snake_case"))],
            NamingConvention.SnakeCase
        );

        return MigrationPlanner.Plan(
            state,
            SchemaShape.Of(declared.Modules, NamingConvention.SnakeCase),
            NamingConvention.SnakeCase,
            declared.Extensions
        );
    }
}
