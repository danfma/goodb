using System.Globalization;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 063: <c>adopt @index(…)</c> is judged against the database as it was before its migration, so a migration
/// that changes what the index is over takes none.
/// </summary>
public sealed class AdoptedIndexRefusalConformanceTests
{
    private const string Created =
        "create module shop; create entity Sale { id: Int @primary; email: String; code: String; at: Int; } "
        + "create module stock; create entity Item { id: Int @primary; code: String @index(name: \"a\"); }";

    private const string Indexed =
        "module shop; alter entity Sale { add index(code, name: \"a_shop\"); }";

    [Test]
    [Arguments(
        "module shop; alter entity Sale { rename email to legacy_email; add email: String?; "
            + "adopt index(email, name: \"i\"); }",
        "renames, drops or makes again the column \"email\""
    )]
    [Arguments(
        "module shop; alter entity Sale { adopt index(email, name: \"i\"); } "
            + "alter entity Sale { rename email to mail; }",
        "renames, drops or makes again the column \"email\""
    )]
    [Arguments(
        "module shop; alter entity Sale { adopt index(email, name: \"i\"); drop email; }",
        "renames, drops or makes again the column \"email\""
    )]
    [Arguments(
        "module shop; alter entity Sale { adopt index(email, name: \"i\"); } rename entity Sale to Sold;",
        "renames or moves its table"
    )]
    [Arguments(
        "module shop; alter entity Sale { adopt index(email, name: \"i\"); } drop entity Sale;",
        "drops its table"
    )]
    [Arguments(
        "module shop; create entity Note { id: Int @primary; email: String; } "
            + "alter entity Note { adopt index(email, name: \"i\"); }",
        "makes its table"
    )]
    public async Task A_migration_that_changes_what_an_adopted_index_is_over_is_refused(
        string migration,
        string reason
    )
    {
        await RefusedAsync(
            "CREATE INDEX i ON shop.sale (email)",
            "CREATE INDEX i ON \"shop.sale\" (email)",
            reason,
            Created,
            migration
        );
    }

    private const string WithDeleted =
        "create module shop; create entity Sale { id: Int @primary; code: String; deleted: Int; at: Int; }";

    private const string Typed = "deleted == 0";

    private const string InSql = "\"deleted = 0\", language: \"sql\"";

    [Test]
    [Arguments("rename deleted to legacy; add deleted: Int?;", "", Typed)]
    [Arguments("rename deleted to legacy; add deleted: Int?;", "", InSql)]
    [Arguments("drop deleted; add deleted: Int?;", "", Typed)]
    [Arguments("drop deleted; add deleted: Int?;", "", InSql)]
    [Arguments("", "rename deleted to legacy;", InSql)]
    public async Task A_column_that_only_the_condition_names_is_kept_too(
        string before,
        string after,
        string where
    )
    {
        await RefusedAsync(
            "CREATE UNIQUE INDEX i ON shop.sale (code) WHERE (deleted = 0)",
            "CREATE UNIQUE INDEX i ON \"shop.sale\" (code) WHERE deleted = 0",
            "renames, drops or makes again the column \"deleted\"",
            WithDeleted,
            $"module shop; alter entity Sale {{ {before} "
                + $"adopt unique(code, where: {where}, name: \"i\"); {after} }}"
        );
    }

    [Test]
    [Arguments("flag == 0")]
    [Arguments("\"flag = 0\", language: \"sql\"")]
    public async Task A_column_that_the_condition_has_only_for_a_while_is_judged(string where)
    {
        await RefusedAsync(
            "CREATE UNIQUE INDEX i ON shop.sale (code) WHERE (deleted = 0)",
            "CREATE UNIQUE INDEX i ON \"shop.sale\" (code) WHERE deleted = 0",
            "renames, drops or makes again the column \"flag\"",
            WithDeleted,
            "module shop; alter entity Sale { add flag: Int?; } "
                + $"alter entity Sale {{ adopt unique(code, where: {where}, name: \"i\"); }} "
                + "alter entity Sale { rename flag to flag2; }"
        );
    }

    [Test]
    public async Task A_reference_whose_columns_exchange_what_they_hold_is_not_kept()
    {
        const string created =
            "create module shop; create entity Seat { a: Int; b: Int; rules { primary(a, b); } } "
            + "create entity Sale { id: Int @primary; seat: Seat; }";

        const string exchanged =
            "module shop; alter entity Sale { adopt index(seat, name: \"i\"); } "
            + "alter entity Seat { rename a to held; rename b to a; rename held to b; }";

        await RefusedAsync(
            "CREATE INDEX i ON shop.sale (seat_a, seat_b)",
            "CREATE INDEX i ON \"shop.sale\" (seat_a, seat_b)",
            "renames, drops or makes again the column \"seat_",
            created,
            exchanged
        );
    }

    // 063 + 078: columns on either side of '??' in an adopted index's condition count toward its refusal.
    [Test]
    [Arguments("rename level to tier;", "level")]
    [Arguments("drop level; add level: Int?;", "level")]
    [Arguments("rename fallback to backup;", "fallback")]
    [Arguments("drop fallback; add fallback: Int?;", "fallback")]
    public async Task Columns_of_a_coalesce_condition_count_in_refusing_an_adopted_index(
        string change,
        string column
    )
    {
        const string created =
            "create module shop; create entity Sale { id: Int @primary; code: String; level: Int?; fallback: Int?; }";

        await RefusedAsync(
            "CREATE UNIQUE INDEX i ON shop.sale (code) WHERE (COALESCE(level, fallback, 0) > 0)",
            "CREATE UNIQUE INDEX i ON \"shop.sale\" (code) WHERE COALESCE(level, fallback, 0) > 0",
            $"renames, drops or makes again the column \"{column}\"",
            created,
            "module shop; alter entity Sale { adopt unique(code, where: (level ?? fallback ?? 0) > 0, name: \"i\"); } "
                + $"alter entity Sale {{ {change} }}"
        );
    }

    [Test]
    public async Task A_column_that_neither_the_key_nor_the_condition_names_may_be_renamed()
    {
        const string adopted =
            "module shop; alter entity Sale { rename at to seen; "
            + "adopt unique(code, where: deleted == 0, name: \"i\"); }";

        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(database, WithDeleted);
        await sqlite.AppliesAsync(WithDeleted);
        await database.ExecuteAsync(
            "CREATE UNIQUE INDEX i ON shop.sale (code) WHERE (deleted = 0)"
        );
        await sqlite.ExecuteAsync(
            "CREATE UNIQUE INDEX i ON \"shop.sale\" (code) WHERE deleted = 0"
        );

        await Assert
            .That((await ApplyAsync(database, WithDeleted, adopted)).Refusal?.Message)
            .IsNull();
        await Assert
            .That((await sqlite.ApplyAsync(WithDeleted, adopted)).Refusal?.Message)
            .IsNull();
    }

    [Test]
    public async Task A_member_renamed_over_the_same_column_keeps_its_adopted_index()
    {
        const string adopted =
            "module shop; alter entity Sale { rename code to sku; alter sku: String @column(\"code\"); "
            + "adopt index(sku, name: \"b\"); }";

        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(database, WithDeleted);
        await sqlite.AppliesAsync(WithDeleted);
        await database.ExecuteAsync("CREATE INDEX b ON shop.sale (code)");
        await sqlite.ExecuteAsync("CREATE INDEX b ON \"shop.sale\" (code)");

        await Assert
            .That((await ApplyAsync(database, WithDeleted, adopted)).Refusal?.Message)
            .IsNull();
        await Assert
            .That((await sqlite.ApplyAsync(WithDeleted, adopted)).Refusal?.Message)
            .IsNull();
    }

    [Test]
    public async Task A_table_is_built_again_beside_a_condition_made_by_hand_in_another_order()
    {
        const string adopted =
            "module shop; alter entity Sale { adopt unique(code, "
            + "where: \"at > 0 AND deleted = 0\", language: \"sql\", name: \"i\"); }";

        const string rebuilt = "module shop; alter entity Sale { alter code: String @unique; }";

        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(database, WithDeleted);
        await sqlite.AppliesAsync(WithDeleted);

        // 'apply' adopts the condition as it is said, and refuses another order; a person writes that one afterwards.
        const string asSaid =
            "CREATE UNIQUE INDEX i ON shop.sale (code) WHERE at > 0 AND deleted = 0";

        const string sqliteAsSaid =
            "CREATE UNIQUE INDEX i ON \"shop.sale\" (code) WHERE at > 0 AND deleted = 0";

        await database.ExecuteAsync(asSaid);
        await sqlite.ExecuteAsync(sqliteAsSaid);

        await Assert
            .That((await ApplyAsync(database, WithDeleted, adopted)).Refusal?.Message)
            .IsNull();

        await Assert
            .That((await sqlite.ApplyAsync(WithDeleted, adopted)).Refusal?.Message)
            .IsNull();

        await database.ExecuteAsync(
            "DROP INDEX shop.i; CREATE UNIQUE INDEX i ON shop.sale (code) WHERE deleted = 0 AND at > 0"
        );

        await sqlite.ExecuteAsync(
            "DROP INDEX i; CREATE UNIQUE INDEX i ON \"shop.sale\" (code) WHERE deleted = 0 AND at > 0"
        );

        await Assert
            .That((await ApplyAsync(database, WithDeleted, adopted, rebuilt)).Refusal?.Message)
            .IsNull();

        await Assert
            .That((await sqlite.ApplyAsync(WithDeleted, adopted, rebuilt)).Refusal?.Message)
            .IsNull();
    }

    [Test]
    public async Task Sqlite_does_not_build_a_table_whose_index_SQL_has_two_columns_exchanged()
    {
        const string indexed =
            "module shop; alter entity Sale { add unique(code, "
            + "where: \"at > deleted\", language: \"sql\", name: \"i\"); }";

        const string exchanged =
            "module shop; alter entity Sale { rename at to held; rename deleted to at; "
            + "rename held to deleted; alter code: String @unique; }";

        await using var sqlite = SqliteAppliedDatabase.Create();

        var report = await sqlite.ApplyAsync(WithDeleted, indexed, exchanged);

        await Assert.That(report.Refusal?.Message).Contains(Moved("i"));
    }

    private static string Moved(string index) =>
        $"index \"{index}\", whose condition in the database names a column that is renamed, or other columns "
        + "than the SQL of the schema does";

    [Test]
    public async Task An_index_that_the_migration_removes_is_not_adopted_in_it()
    {
        await RefusedAsync(
            "SELECT 1",
            "SELECT 1",
            "removes an index of that name from its table",
            Created,
            Indexed,
            "module shop; alter entity Sale { remove index(name: \"a_shop\"); } "
                + "alter entity Sale { adopt index(code, name: \"a_shop\"); }"
        );
    }

    [Test]
    public async Task An_index_of_the_same_name_that_another_table_loses_is_no_matter()
    {
        const string adopted =
            "module stock; alter entity Item { remove index(name: \"a\"); } "
            + "module shop; alter entity Sale { adopt index(code, name: \"a\"); }";

        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(database, Created);
        await sqlite.AppliesAsync(Created);
        await database.ExecuteAsync("CREATE INDEX a ON shop.sale (code)");

        // SQLite has one namespace of indexes, so it is judged by what is written of it.
        var report = await ApplyAsync(database, Created, adopted);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert
            .That(Directory(Created, adopted).Sequence.Migrations[1].Unwritable?.Message)
            .IsNull();
        await Assert
            .That(SqliteDirectory(Created, adopted).Sequence.Migrations[1].Unwritable?.Message)
            .IsNull();
    }

    [Test]
    public async Task An_index_is_adopted_with_the_entity_whose_table_has_it()
    {
        const string external =
            "create module shop; external entity Coupon { id: Int @primary; code: String; }";

        const string adopted =
            "module shop; adopt entity Coupon { id: Int @primary; code: String; } "
            + "alter entity Coupon { adopt index(code, name: \"i\"); }";

        const string table =
            "CREATE TABLE {0} (id integer PRIMARY KEY, code text NOT NULL); CREATE INDEX i ON {0} (code)";

        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await database.ExecuteAsync(
            "CREATE SCHEMA shop; "
                + string.Format(CultureInfo.InvariantCulture, table, "shop.coupon")
        );
        await sqlite.ExecuteAsync(
            string.Format(CultureInfo.InvariantCulture, table, "\"shop.coupon\"")
        );

        var report = await ApplyAsync(database, external, adopted);
        var sqliteReport = await sqlite.ApplyAsync(external, adopted);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(sqliteReport.Refusal?.Message).IsNull();
    }

    [Test]
    public async Task A_reference_that_shares_a_column_names_its_adopted_index()
    {
        const string school = """
            create module school;
            create entity Tenant { id: Int @primary; }
            create entity Student { id: Int; tenant: Tenant; rules { primary(tenant, id); } }
            create entity Enrollment { id: Int @primary; tenant: Tenant; student: Student by (tenant shared, id); }
            """;

        const string adopted = "module school; alter entity Enrollment { adopt index(student); }";

        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(database, school);
        await sqlite.AppliesAsync(school);
        await database.ExecuteAsync(
            "CREATE INDEX enrollment_tenant_id_student_id_idx ON school.enrollment (tenant_id, student_id)"
        );
        await sqlite.ExecuteAsync(
            "CREATE INDEX \"school.enrollment_tenant_id_student_id_idx\" "
                + "ON \"school.enrollment\" (tenant_id, student_id)"
        );

        await Assert.That((await ApplyAsync(database, school, adopted)).Refusal?.Message).IsNull();
        await Assert.That((await sqlite.ApplyAsync(school, adopted)).Refusal?.Message).IsNull();
    }

    [Test]
    public async Task An_index_removed_beside_the_adoption_of_its_like_is_dropped()
    {
        const string swapped =
            "module shop; alter entity Sale { remove index(name: \"a_shop\"); "
            + "adopt index(code, name: \"b_shop\"); }";

        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(database, Created, Indexed);
        await sqlite.AppliesAsync(Created, Indexed);
        await database.ExecuteAsync("CREATE INDEX b_shop ON shop.sale (code)");
        await sqlite.ExecuteAsync("CREATE INDEX b_shop ON \"shop.sale\" (code)");

        var report = await ApplyAsync(database, Created, Indexed, swapped);
        var sqliteReport = await sqlite.ApplyAsync(Created, Indexed, swapped);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(sqliteReport.Refusal?.Message).IsNull();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT indexname FROM pg_indexes WHERE schemaname = 'shop' AND indexname LIKE '%shop' ORDER BY 1"
                )
            )
            .IsEquivalentTo(["b_shop"]);

        await Assert
            .That(
                await sqlite.RowsAsync(
                    "SELECT name FROM sqlite_schema WHERE name IN ('a_shop', 'b_shop')"
                )
            )
            .IsEquivalentTo(["b_shop"]);
    }

    [Test]
    public async Task A_table_is_built_again_beside_an_adopted_condition_written_without_parentheses()
    {
        const string adopted =
            "module shop; alter entity Sale { "
            + "adopt unique(code, where: \"at = 0\", language: \"sql\", name: \"live\"); }";

        const string rebuilt =
            "module shop; alter entity Sale { rename email to mail; alter code: String @unique; }";

        const string moved =
            "module shop; alter entity Sale { rename at to seen; alter mail: String @unique; }";

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(Created);
        await sqlite.ExecuteAsync("CREATE UNIQUE INDEX live ON \"shop.sale\" (code) WHERE at = 0");
        await sqlite.AppliesAsync(Created, adopted);

        await sqlite.AppliesAsync(Created, adopted, rebuilt);

        await Assert
            .That(await sqlite.RowsAsync("SELECT sql FROM sqlite_schema WHERE name = 'live'"))
            .IsEquivalentTo(["CREATE UNIQUE INDEX live ON \"shop.sale\" (code) WHERE at = 0"]);

        var report = await sqlite.ApplyAsync(Created, adopted, rebuilt, moved);

        await Assert.That(report.Refusal?.Message).Contains(Moved("live"));
    }

    [Test]
    public async Task An_index_is_found_beside_a_trigger_of_its_name()
    {
        const string adopted = "module shop; alter entity Sale { adopt index(code, name: \"i\"); }";

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(Created);
        await sqlite.ExecuteAsync(
            "CREATE TRIGGER i AFTER INSERT ON \"shop.sale\" BEGIN SELECT 1; END; "
                + "CREATE INDEX i ON \"shop.sale\" (code)"
        );

        await Assert.That((await sqlite.ApplyAsync(Created, adopted)).Refusal?.Message).IsNull();

        var status = await IndexDrift.StatusAsync(sqlite, Created, adopted);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
    }

    private static async Task RefusedAsync(
        string byHand,
        string sqliteByHand,
        string reason,
        params string[] texts
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(database, texts[..^1]);
        await sqlite.AppliesAsync(texts[..^1]);
        await database.ExecuteAsync(byHand);
        await sqlite.ExecuteAsync(sqliteByHand);

        var report = await ApplyAsync(database, texts);
        var sqliteReport = await sqlite.ApplyAsync(texts);

        await Assert.That(report.Refusal?.Message).Contains(reason);
        await Assert.That(sqliteReport.Refusal?.Message).Contains(reason);
        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(texts.Length - 1);
    }

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            Directory(texts),
            allowDestructive: true
        );
}
