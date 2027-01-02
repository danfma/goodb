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

/// <summary>099: an external view is looked for, and never made, changed or dropped.</summary>
public sealed class ExternalViewConformanceTests
{
    private const string Tables = """
        create module sales
        create entity Sale { id: Int @primary; shop: Int; amount: Int }
        """;

    private const string View =
        "external @table(\"revenue\") view sales.Revenue { shop: Int; total: Int @column(\"sum\") }";

    private const string Entity =
        "external @table(\"revenue\") entity sales.Revenue { shop: Int @primary; total: Int @column(\"sum\") }";

    private const string Adopted =
        "adopt @table(\"revenue\") view sales.Revenue { from s in Sale where s.amount > 1 select { s.shop; s.amount } }";

    private const string PostgreSqlView =
        "CREATE VIEW sales.revenue WITH (security_invoker = true) AS SELECT shop, amount AS sum FROM sales.sale";

    // SQLite gives a column that is computed no type.
    private const string SqliteView =
        "CREATE VIEW \"revenue\" AS SELECT shop, amount + 0 AS sum FROM \"sales.sale\"";

    private const string Made =
        "create @table(\"revenue\") view sales.Revenue { from s in Sale where s.amount > 1 select { s.shop; s.amount } }";

    private const string Left =
        "external @table(\"revenue\") view sales.Revenue { shop: Int; amount: Int }";

    private const string Invoker = " WITH (security_invoker = true) ";

    [Test]
    [Arguments("SELECT 1", View, "the view \"sales\".\"revenue\" is not there")]
    [Arguments(
        "CREATE TABLE sales.revenue (shop int, sum int)",
        View,
        "\"sales\".\"revenue\" is a table; write 'external entity Revenue' in place of 'external view Revenue'"
    )]
    [Arguments(
        "CREATE VIEW sales.revenue AS SELECT 1 AS shop",
        View,
        "column \"sum\" of \"sales\".\"revenue\" (external view sales.Revenue)"
    )]
    [Arguments(
        "CREATE VIEW sales.revenue AS SELECT 1 AS shop, 'a'::text AS sum",
        View,
        "column \"sum\" of \"sales\".\"revenue\" is text, and the declared type is integer"
    )]
    [Arguments(
        PostgreSqlView,
        Entity,
        "\"sales\".\"revenue\" is a view; write 'external view Revenue' in place of 'external entity Revenue'. A view has no key, so in place of 'GetAsync' write 'query revenue_by_shop(shop: Int) { from r in Revenue where r.shop == shop select r }'"
    )]
    [Arguments(
        "CREATE MATERIALIZED VIEW sales.revenue AS SELECT 1 AS shop, 2 AS sum",
        "external @table(\"revenue\") entity sales.Revenue { shop: Int }",
        "\"sales\".\"revenue\" is a view; write 'external view Revenue' in place of 'external entity Revenue'\n"
    )]
    public async Task PostgreSql_is_refused_what_it_has_otherwise(
        string sql,
        string declared,
        string expected
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Tables);
        await database.ExecuteAsync(sql);
        var directory = Directory(Tables, declared);

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);
        var status = await StatusAsync(database, directory);
        await database.ExecuteAsync("DROP TABLE goodb.migration_history");

        var baseline = await new MigrationRecorder(
            directory,
            database.DataSource,
            "1"
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM436");
        await Assert.That(report.Refusal!.Message).Contains(expected);
        await Assert.That(report.Applied).IsEmpty();
        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM436"]);
        await Assert.That(baseline.Refusal?.Code).IsEqualTo("ORM436");
    }

    [Test]
    [Arguments("SELECT 1", View, "the view \"revenue\" is not there")]
    [Arguments(
        "CREATE TABLE \"revenue\" (shop INTEGER, sum INTEGER)",
        View,
        "\"revenue\" is a table; write 'external entity Revenue'"
    )]
    [Arguments(
        "CREATE VIEW \"revenue\" AS SELECT shop FROM \"sales.sale\"",
        View,
        "column \"sum\" of \"revenue\" (external view sales.Revenue)"
    )]
    [Arguments(
        SqliteView,
        Entity,
        "\"revenue\" is a view; write 'external view Revenue' in place of 'external entity Revenue'. A view has no key"
    )]
    public async Task SQLite_is_refused_what_it_has_otherwise(
        string sql,
        string declared,
        string expected
    )
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Tables);
        await database.ExecuteAsync(sql);

        var report = await database.ApplyAsync(SqliteDirectory(Tables, declared));

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM436");
        await Assert.That(report.Refusal!.Message).Contains(expected);
    }

    [Test]
    public async Task What_is_there_is_left_as_it_is()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await AppliesAsync(postgres, Tables);
        await postgres.ExecuteAsync(PostgreSqlView);
        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(Tables);
        await sqlite.ExecuteAsync(SqliteView);

        const string Forgotten = "drop view sales.Revenue";

        await AppliesAsync(postgres, Tables, View);
        await sqlite.AppliesAsync(Tables, View);
        var status = await StatusAsync(postgres, Directory(Tables, View));
        await AppliesAsync(postgres, Tables, View, Forgotten);
        await sqlite.AppliesAsync(Tables, View, Forgotten);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Warnings).IsEmpty();

        await Assert
            .That(
                await postgres.RowsAsync("SELECT count(*) FROM pg_views WHERE viewname = 'revenue'")
            )
            .IsEquivalentTo(["1"]);

        await Assert
            .That(await sqlite.RowsAsync("SELECT type FROM sqlite_schema WHERE name = 'revenue'"))
            .IsEquivalentTo(["view"]);
    }

    // The history had it as an entity until the rule changed: what the last migration says is what is looked for.
    [Test]
    public async Task A_history_that_had_an_external_entity_goes_on()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Tables);
        await database.ExecuteAsync(PostgreSqlView);

        await AppliesAsync(database, Tables, Entity, View);

        await Assert
            .That((await StatusAsync(database, Directory(Tables, Entity, View))).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    // From nothing, and in one file with a change of what it reads.
    [Test]
    [Arguments(Made, Left)]
    [Arguments(Made, "alter entity sales.Sale { alter amount: Long }\n" + Left)]
    [Arguments(Made + "\n" + Left, "alter entity sales.Sale { add note: String? }")]
    [Arguments(
        Made + "\nrename module sales to shop",
        "module shop\nexternal @table(\"revenue\") view Revenue { shop: Int; amount: Int }"
    )]
    public async Task A_view_that_is_left_to_another_stays(string first, string second)
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        await AppliesAsync(postgres, Tables, first, second);
        await sqlite.AppliesAsync(Tables, first, second);

        await Assert
            .That(
                await postgres.RowsAsync("SELECT count(*) FROM pg_views WHERE viewname = 'revenue'")
            )
            .IsEquivalentTo(["1"]);

        await Assert
            .That(await sqlite.RowsAsync("SELECT count(*) FROM sqlite_schema WHERE type = 'view'"))
            .IsEquivalentTo(["1"]);
    }

    [Test]
    public async Task An_adopted_view_is_compared_and_then_followed()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        const string Reader =
            "create view sales.Shops { from r in Revenue select { r.shop; r.amount } }";
        const string Longer = "alter entity sales.Sale { alter amount: Long }";
        string[] texts = [Tables, Made, Left, Reader, Adopted, Longer];

        await AppliesAsync(postgres, texts);
        await sqlite.AppliesAsync(texts);
        var status = await StatusAsync(postgres, Directory(texts));

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Warnings).IsEmpty();

        await Assert
            .That(
                await postgres.RowsAsync(
                    "SELECT format_type(atttypid, NULL) FROM pg_attribute WHERE attrelid = 'sales.shops'::regclass AND attname = 'amount'"
                )
            )
            .IsEquivalentTo(["bigint"]);
    }

    // 308: to adopt runs nothing, so the first of the two stays as it is.
    [Test]
    public async Task Two_of_which_one_reads_the_other_are_adopted_in_one_file()
    {
        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(Tables);

        await sqlite.ExecuteAsync(
            "CREATE VIEW \"sales.whole\" (\"id\", \"amount\") AS SELECT \"s\".\"id\", \"s\".\"amount\" FROM \"sales.sale\" \"s\"; "
                + "CREATE VIEW \"sales.part\" (\"id\") AS SELECT \"w\".\"id\" FROM \"sales.whole\" \"w\""
        );

        await sqlite.AppliesAsync(
            Tables,
            "module sales\nexternal view Whole { id: Int; amount: Int }\nexternal view Part { id: Int }",
            "module sales\nadopt view Whole { from s in Sale select { s.id; s.amount } }\nadopt view Part { from w in Whole select { w.id } }"
        );

        await Assert
            .That(await sqlite.RowsAsync("SELECT count(*) FROM sqlite_schema WHERE type = 'view'"))
            .IsEquivalentTo(["2"]);
    }

    [Test]
    [Arguments(
        "CREATE VIEW sales.revenue AS SELECT shop, amount FROM sales.sale WHERE amount > 1",
        "\"sales\".\"revenue\" is not the view of the file: it has no 'security_invoker'; run 'ALTER VIEW \"sales\".\"revenue\" SET (security_invoker = true)'"
    )]
    [Arguments(
        "CREATE VIEW sales.revenue WITH (security_invoker = true) AS SELECT shop, amount FROM sales.sale WHERE amount > 2",
        "its query is another one"
    )]
    [Arguments(
        "CREATE MATERIALIZED VIEW sales.revenue AS SELECT shop, amount FROM sales.sale WHERE amount > 1",
        "it is a materialized view"
    )]
    [Arguments(
        "CREATE VIEW sales.revenue WITH (security_invoker = true) AS SELECT shop FROM sales.sale",
        "it lacks the columns \"amount\""
    )]
    [Arguments("SELECT 1", "the view \"sales\".\"revenue\" is not there")]
    public async Task PostgreSql_does_not_have_adopted_what_is_another_view(
        string sql,
        string expected
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Tables);
        await database.ExecuteAsync(sql);

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(Tables, Left, Adopted + "\ncreate entity sales.Late { id: Int @primary }")
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM691");
        await Assert.That(report.Refusal!.Message).Contains(expected);
        await Assert.That(report.Applied.Count).IsEqualTo(1);

        await Assert
            .That(await database.RowsAsync("SELECT to_regclass('sales.late') IS NULL"))
            .IsEquivalentTo(["True"]);
    }

    [Test]
    public async Task Another_query_is_told_with_both_texts()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Tables);

        await database.ExecuteAsync(
            "CREATE VIEW sales.revenue WITH (security_invoker = true) AS SELECT shop, amount FROM sales.sale WHERE amount > 2"
        );

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(Tables);

        await sqlite.ExecuteAsync(
            "CREATE VIEW \"revenue\" (shop, amount) AS SELECT shop, amount FROM \"sales.sale\" WHERE amount > 2"
        );

        var postgresReport = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(Tables, Left, Adopted)
        );

        var sqliteReport = await sqlite.ApplyAsync(SqliteDirectory(Tables, Left, Adopted));

        foreach (var report in new[] { postgresReport, sqliteReport })
        {
            await Assert.That(report.Refusal?.Code).IsEqualTo("ORM691");
            await Assert.That(report.Refusal!.Message).Contains("> 2").And.Contains("> 1");
        }
    }

    [Test]
    public async Task A_script_says_that_an_adopted_view_is_not_compared()
    {
        var script = MigrationScript
            .Write(Directory(Tables, Left, Adopted).Sequence, "1", allowDestructive: false)
            .Script!;

        await Assert.That(script).DoesNotContain("CREATE VIEW");
        await Assert.That(script).Contains("the adopted view \"revenue\" is not compared");
    }

    [Test]
    [Arguments(
        "CREATE VIEW sales.revenue AS SELECT shop, amount AS sum FROM sales.sale",
        "revenue",
        false
    )]
    [Arguments(
        "CREATE VIEW sales.inner_v AS SELECT * FROM sales.sale; CREATE VIEW sales.revenue"
            + Invoker
            + "AS SELECT shop, amount AS sum FROM sales.inner_v",
        "inner_v",
        false
    )]
    [Arguments(
        "CREATE MATERIALIZED VIEW sales.revenue AS SELECT shop, amount AS sum FROM sales.sale",
        "revenue",
        true
    )]
    [Arguments(
        "CREATE MATERIALIZED VIEW sales.daily AS SELECT * FROM sales.sale; CREATE VIEW sales.revenue"
            + Invoker
            + "AS SELECT shop, amount AS sum FROM sales.daily",
        "daily",
        true
    )]
    public async Task Status_warns_of_a_view_that_leaves_the_policies_behind(
        string sql,
        string through,
        bool isStored
    )
    {
        var status = await ReadAsync(sql);

        var expected = isStored
            ? $"The external view \"sales\".\"revenue\" reads \"sales\".\"sale\", which has row level security, through the materialized view \"sales\".\"{through}\", which has none: it shows every row that the last refresh read."
            : $"The external view \"sales\".\"revenue\" reads \"sales\".\"sale\", which has row level security, through a view without 'security_invoker': it shows what the owner of that view may read. Its owner corrects it with 'ALTER VIEW \"sales\".\"{through}\" SET (security_invoker = true)'.";

        await Assert.That(status.Warnings).IsEquivalentTo([expected]);
        await Assert.That(status.Divergences).IsEmpty();
    }

    [Test]
    [Arguments(
        "CREATE VIEW sales.revenue" + Invoker + "AS SELECT shop, amount AS sum FROM sales.sale"
    )]
    [Arguments(
        "CREATE VIEW sales.inner_v"
            + Invoker
            + "AS SELECT * FROM sales.sale; CREATE VIEW sales.revenue AS SELECT shop, amount AS sum FROM sales.inner_v"
    )]
    [Arguments("CREATE VIEW sales.revenue AS SELECT 1 AS shop, 2 AS sum")]
    [Arguments(
        "CREATE TABLE sales.open (shop int, sum int); CREATE VIEW sales.revenue AS SELECT * FROM sales.open"
    )]
    public async Task Status_does_not_warn_of_one_that_holds_them(string sql)
    {
        await Assert.That((await ReadAsync(sql)).Warnings).IsEmpty();
    }

    // Every way of three views to a table, from the one that is declared down: with the option, without it, and one that
    // keeps rows. What a role reads through each says which of them leaves the policy behind.
    [Test]
    public async Task Status_warns_of_the_views_that_show_what_the_policy_hides_and_of_no_other()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Tables);
        var role = $"reader_{Guid.NewGuid():N}";

        await database.ExecuteAsync(
            $"CREATE ROLE {role}; GRANT USAGE ON SCHEMA sales TO {role}; "
                + "INSERT INTO sales.sale (id, shop, amount) VALUES (1, 1, 1), (2, 2, 2); "
                + "ALTER TABLE sales.sale ENABLE ROW LEVEL SECURITY; "
                + "CREATE POLICY of_shop ON sales.sale USING (shop = 1)"
        );

        string[] kinds = ["with", "without", "stored"];

        var ways = (
            from top in kinds
            from middle in kinds
            from bottom in kinds
            select (Name: $"{top}_{middle}_{bottom}", Kinds: new[] { bottom, middle, top })
        ).ToList();

        foreach (var (name, below) in ways)
        {
            var read = "sales.sale";

            foreach (var (kind, at) in below.Select((x, i) => (x, i)))
            {
                var view = at == 2 ? $"sales.{name}" : $"sales.{name}_{at}";

                var head = kind switch
                {
                    "with" => $"CREATE VIEW {view}{Invoker}",
                    "without" => $"CREATE VIEW {view} ",
                    _ => $"CREATE MATERIALIZED VIEW {view} ",
                };

                await database.ExecuteAsync($"{head}AS SELECT shop FROM {read}");
                read = view;
            }
        }

        await database.ExecuteAsync($"GRANT SELECT ON ALL TABLES IN SCHEMA sales TO {role}");

        var declared = string.Join(
            '\n',
            ways.Select(x =>
                $"external @table(\"{x.Name}\") view sales.{NameOf(x.Name)} {{ shop: Int }}"
            )
        );

        await AppliesAsync(database, Tables, declared);
        var status = await StatusAsync(database, Directory(Tables, declared));

        var counts = await database.RowsAsync(
            $"SET ROLE {role}; "
                + string.Join(
                    " UNION ALL ",
                    ways.Select(x => $"SELECT '{x.Name}', count(*) FROM sales.{x.Name}")
                )
        );

        var letsOut = counts
            .Where(x => x.EndsWith("|2", StringComparison.Ordinal))
            .Select(x => x.Split('|')[0])
            .ToList();

        var warned = ways.Select(x => x.Name)
            .Where(x =>
                status.Warnings.Any(y => y.Contains($"The external view \"sales\".\"{x}\" "))
            )
            .ToList();

        await database.ExecuteAsync($"DROP OWNED BY {role}; DROP ROLE {role}");

        await Assert.That(counts.Count).IsEqualTo(27);
        await Assert.That(letsOut.Count).IsEqualTo(23);
        await Assert.That(warned).IsEquivalentTo(letsOut);
    }

    private static string NameOf(string view) =>
        string.Concat(view.Split('_').Select(x => char.ToUpperInvariant(x[0]) + x[1..]));

    private static async Task<MigrationStatus> ReadAsync(string sql)
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Tables);

        // With a policy, as a table that has none is a warning of its own (#465).
        await database.ExecuteAsync(
            "ALTER TABLE sales.sale ENABLE ROW LEVEL SECURITY; "
                + "CREATE POLICY of_shop ON sales.sale USING (shop = 1); "
                + sql
        );

        await AppliesAsync(database, Tables, View);

        return await StatusAsync(database, Directory(Tables, View));
    }

    private static async Task AppliesAsync(AppliedDatabase database, params string[] texts)
    {
        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(texts)
        );

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    private static async Task<MigrationStatus> StatusAsync(
        AppliedDatabase database,
        PreparedDirectory directory
    ) =>
        await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);
}
