using Goodb.Migrations.Applying;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 063: the indexes of migrations written by hand, on both databases.</summary>
public sealed class IndexMigrationConformanceTests
{
    private const string Created = """
        create module shop;
        create         entity Sale {
          id: Int @primary;
          status: String @index;
          at: Int;
          code: String;
          deleted: Int;
          tags: List<String> @postgres::index(using: "gin");

          rules {
            index(status, at desc);
            unique(code, where: deleted == 0);
          }
        }
        """;

    private const string Rows =
        "sql { INSERT INTO shop.sale (id, status, at, code, deleted, tags) VALUES (1, 'a', 1, 'x', 0, '{}'), "
        + "(2, 'a', 2, 'x', 1, '{}'); }";

    private const string SqliteRows =
        "sql { INSERT INTO \"shop.sale\" (id, status, at, code, deleted, tags) VALUES (1, 'a', 1, 'x', 0, '[]'), "
        + "(2, 'a', 2, 'x', 1, '[]'); }";

    private const string PostgreSqlNames =
        "SELECT schemaname || '.' || tablename || ' ' || indexname FROM pg_indexes WHERE schemaname LIKE 'shop%' "
        + "AND indexname NOT LIKE '%_pkey' ORDER BY 1";

    private const string SqliteNames =
        "SELECT tbl_name || ' ' || name FROM sqlite_master WHERE type = 'index' AND sql IS NOT NULL ORDER BY 1";

    [Test]
    public async Task PostgreSql_takes_the_indexes_through_every_change()
    {
        await Assert
            .That(await PostgreSqlAsync(Created))
            .IsEqualTo(
                "shop.sale sale_code_key, shop.sale sale_status_at_idx, shop.sale sale_status_idx, "
                    + "shop.sale sale_tags_idx"
            );

        await Assert
            .That(
                await PostgreSqlAsync(
                    Created,
                    "alter entity Sale { add index(at, name: \"by_at\"); remove index(name: \"sale_status_idx\"); }"
                )
            )
            .IsEqualTo(
                "shop.sale by_at, shop.sale sale_code_key, shop.sale sale_status_at_idx, shop.sale sale_tags_idx"
            );

        await Assert
            .That(await PostgreSqlAsync(Created, "alter entity Sale { rename status to state; }"))
            .IsEqualTo(
                "shop.sale sale_code_key, shop.sale sale_state_at_idx, shop.sale sale_state_idx, "
                    + "shop.sale sale_tags_idx"
            );

        await Assert
            .That(await PostgreSqlAsync(Created, "rename entity Sale to Order;"))
            .IsEqualTo(
                "shop.order order_code_key, shop.order order_status_at_idx, shop.order order_status_idx, "
                    + "shop.order order_tags_idx"
            );

        await Assert
            .That(await PostgreSqlAsync(Created, "alter module shop @schema(\"shop_two\");"))
            .IsEqualTo(
                "shop_two.sale sale_code_key, shop_two.sale sale_status_at_idx, "
                    + "shop_two.sale sale_status_idx, shop_two.sale sale_tags_idx"
            );

        await Assert
            .That(
                await PostgreSqlAsync(
                    Created,
                    "alter @table(\"sale\", schema: \"shop_two\") entity Sale;"
                )
            )
            .IsEqualTo(
                "shop_two.sale sale_code_key, shop_two.sale sale_status_at_idx, "
                    + "shop_two.sale sale_status_idx, shop_two.sale sale_tags_idx"
            );

        await Assert
            .That(await PostgreSqlAsync(Created, "alter entity Sale { drop status; }"))
            .IsEqualTo("shop.sale sale_code_key, shop.sale sale_tags_idx");

        await Assert
            .That(await PostgreSqlAsync(Created, "alter entity Sale { keep at; }"))
            .IsEqualTo(
                "shop.sale sale_code_key, shop.sale sale_status_idx, shop.sale sale_tags_idx"
            );
    }

    [Test]
    public async Task Sqlite_takes_the_indexes_through_every_change()
    {
        await Assert
            .That(await SqliteAsync(Created))
            .IsEqualTo(
                "shop.sale shop.sale_code_key, shop.sale shop.sale_status_at_idx, shop.sale shop.sale_status_idx"
            );

        await Assert
            .That(
                await SqliteAsync(
                    Created,
                    "alter entity Sale { add index(at, name: \"by_at\"); remove index(name: \"sale_status_idx\"); }"
                )
            )
            .IsEqualTo(
                "shop.sale by_at, shop.sale shop.sale_code_key, shop.sale shop.sale_status_at_idx"
            );

        await Assert
            .That(await SqliteAsync(Created, "alter entity Sale { rename status to state; }"))
            .IsEqualTo(
                "shop.sale shop.sale_code_key, shop.sale shop.sale_state_at_idx, shop.sale shop.sale_state_idx"
            );

        await Assert
            .That(await SqliteAsync(Created, "rename entity Sale to Order;"))
            .IsEqualTo(
                "shop.order shop.order_code_key, shop.order shop.order_status_at_idx, "
                    + "shop.order shop.order_status_idx"
            );

        // A member that goes, and one that changes its type, have the table made again.
        await Assert
            .That(await SqliteAsync(Created, "alter entity Sale { drop status; }"))
            .IsEqualTo("shop.sale shop.sale_code_key");

        await Assert
            .That(await SqliteAsync(Created, "alter entity Sale { alter at: Long; }"))
            .IsEqualTo(
                "shop.sale shop.sale_code_key, shop.sale shop.sale_status_at_idx, shop.sale shop.sale_status_idx"
            );
    }

    [Test]
    public async Task A_partial_unique_index_is_added_over_rows_that_repeat_only_outside_it()
    {
        const string plain =
            "create module shop; create entity Sale { id: Int @primary; status: String; at: Int; code: String; "
            + "deleted: Int; tags: List<String>; }";

        const string added = "alter entity Sale { add unique(code, where: deleted == 0); }";

        const string whole =
            "alter entity Sale { add index(code); add unique(code, where: at > 0, name: \"all\"); }";

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var accepted = await ApplyPostgreSqlAsync(postgres, plain, Rows, added);
        var sqliteAccepted = await sqlite.ApplyAsync(plain, SqliteRows, added);
        var refused = await ApplyPostgreSqlAsync(postgres, plain, Rows, added, whole);
        var sqliteRefused = await sqlite.ApplyAsync(plain, SqliteRows, added, whole);

        await Assert.That(accepted.Refusal?.Message).IsNull();
        await Assert.That(sqliteAccepted.Refusal?.Message).IsNull();
        await Assert.That(refused.Refusal?.Message).Contains("has rows that repeat");
        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM244");
        await Assert.That(sqliteRefused.Refusal?.Message).Contains("has rows that repeat");
        await Assert.That(sqliteRefused.Refusal?.Code).IsEqualTo("ORM244");
    }

    [Test]
    public async Task The_script_makes_the_indexes_that_apply_makes()
    {
        const string changed =
            "alter entity Sale { rename status to state; add index(at, where: at > 0, name: \"ix_at\"); }";

        var sequence = Directory(Created, changed).Sequence;
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var script = MigrationScript.Write(sequence, AppliedDatabase.ToolVersion).Script!;
        var errors = await postgres.RunWithPsqlAsync(script);

        var sqliteScript = MigrationScript
            .Write(SqliteDirectory(Created, changed).Sequence, SqliteAppliedDatabase.ToolVersion)
            .Script!;

        await sqlite.RunScriptAsync(sqliteScript);

        await Assert.That(errors).DoesNotContain("ERROR");

        await Assert
            .That(string.Join(", ", await postgres.RowsAsync(PostgreSqlNames)))
            .IsEqualTo(await PostgreSqlAsync(Created, changed));

        await Assert
            .That(string.Join(", ", await sqlite.RowsAsync(SqliteNames)))
            .IsEqualTo(await SqliteAsync(Created, changed));
    }

    // The name that the table has on its way is one that an index of the schema it goes to holds.
    [Test]
    public async Task A_table_goes_to_a_schema_where_an_index_has_its_old_name()
    {
        const string created =
            "create module shop; create entity A { id: Int @primary; } "
            + "create @table(\"b\", schema: \"shop_other\") "
            + "entity B { id: Int @primary; v: Int @index(name: \"a\"); }";

        const string moved = "alter @table(\"y\", schema: \"shop_other\") entity A;";

        await PostgreSqlAsync(created, moved);
        await SqliteAsync(created, moved);
    }

    // The index follows its table to another name, and a second table takes the one that the index had.
    [Test]
    [Arguments("alter @table(\"c\") entity A; alter @table(\"a_v_idx\") entity B;")]
    [Arguments("alter @table(\"a_v_idx\") entity B; alter @table(\"c\") entity A;")]
    public async Task A_table_takes_the_name_that_a_renamed_index_had(string moved)
    {
        const string created =
            "create module shop; create entity A { id: Int @primary; v: Int @index; } "
            + "create entity B { id: Int @primary; }";

        await PostgreSqlAsync(created, moved);
        await SqliteAsync(created, moved);
    }

    private static async Task<ApplyReport> ApplyPostgreSqlAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            Directory(texts),
            allowDestructive: true
        );

    private static async Task<string> PostgreSqlAsync(params string[] texts)
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var report = await ApplyPostgreSqlAsync(database, texts);

        await Assert.That(report.Refusal?.Message).IsNull();

        return string.Join(", ", await database.RowsAsync(PostgreSqlNames));
    }

    private static async Task<string> SqliteAsync(params string[] texts)
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(texts);
        var names = string.Join(", ", await database.RowsAsync(SqliteNames));

        await Assert.That(await database.DifferenceAsync(texts)).IsEmpty();

        return names;
    }
}
