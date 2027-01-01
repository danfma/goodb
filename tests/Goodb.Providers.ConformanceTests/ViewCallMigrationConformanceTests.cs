using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A view (099) that calls a function of the database (042), in the migrations of both databases: what <c>create</c> writes
/// is applied, follows its function, and is what <c>status</c>, <c>baseline</c> and <c>adopt</c> compare.
/// </summary>
public sealed class ViewCallMigrationConformanceTests
{
    private const string Schema = """
        module shop
        function fold(value: String): String = "lower"
        entity Sale { id: Int @primary; code: String; at: Int; rules { index(fold(code)) } }
        view Again { from f in Folded where fold(f.code) != "none" select { f.id; f.code } }
        view Folded { from s in Sale select { s.id; code = fold(s.code) } }
        @materialized view Kept { from f in Folded select { f.id; code = fold(f.code) } rules { primary(id) } }
        """;

    private const string Rows = """
        module shop
        insert Sale s { s.id = 1; s.code = "Ab"; s.at = 1 }
        insert Sale s { s.id = 2; s.code = "None"; s.at = 2 }
        """;

    private const string Declared = """
        create module shop
        create function fold(value: String): String = "lower"
        create entity Sale { id: Int @primary; code: String }
        """;

    private const string Query =
        "view shop.Folded { from s in Sale select { code = fold(s.code) } }";

    private const string Left = "external view shop.Folded { code: String }";

    private const string Sales = """
        create module shop
        create entity Sale { id: Int @primary; code: String; at: Int }
        """;

    private const string SaleRows = """
        module shop
        insert Sale s { s.id = 1; s.code = "a"; s.at = 5 }
        insert Sale s { s.id = 2; s.code = "a"; s.at = 5 }
        insert Sale s { s.id = 3; s.code = "b"; s.at = 7 }
        """;

    [Test]
    public async Task What_create_writes_is_applied_and_follows_the_function_and_the_table()
    {
        var made = Created([], Schema);

        var changed = Schema.Replace("\"lower\"", "\"upper\"", StringComparison.Ordinal);
        var altered = Created([made, Rows], changed);

        var longer = changed.Replace("at: Int", "at: Long", StringComparison.Ordinal);
        var retyped = Created([made, Rows, altered], longer);

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        await AppliesAsync(postgres, made, Rows);
        await sqlite.AppliesAsync(made, Rows);

        await Assert.That(await RowsAsync(postgres, sqlite, "again")).IsEqualTo("1|ab");

        // Its rows are those of its last refresh, which SQLite has none of.
        await postgres.ExecuteAsync("REFRESH MATERIALIZED VIEW shop.kept");
        await Assert.That(await RowsAsync(postgres, sqlite, "kept")).IsEqualTo("1|ab, 2|none");

        string[] texts = [made, Rows, altered, retyped];
        await AppliesAsync(postgres, texts);
        await sqlite.AppliesAsync(texts);

        await Assert.That(await RowsAsync(postgres, sqlite, "again")).IsEqualTo("1|AB, 2|NONE");
        await Assert.That(await RowsAsync(postgres, sqlite, "kept")).IsEqualTo("1|AB, 2|NONE");

        foreach (
            var status in new[]
            {
                await IndexDrift.StatusAsync(postgres, texts),
                await IndexDrift.StatusAsync(sqlite, texts),
            }
        )
        {
            await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
            await Assert.That(status.Warnings).IsEmpty();
        }
    }

    // Feature 111: the value of the view is held without '@pure', and written in its place with it.
    [Test]
    public async Task Pure_is_written_as_an_alter_and_makes_the_view_again()
    {
        const string schema = """
            module shop
            function size(value: Int): Int = "abs"
            entity Sale { id: Int @primary; code: String; at: Int @default(size(-3)) }
            view Sized { let five = size(-5) from s in Sale select { s.id; five; rest = five - s.id } }
            """;

        const string rows = "module shop\ninsert Sale s { s.id = 1; s.code = \"a\"; s.at = 1 }";
        const string query = "SELECT id, five, rest FROM shop.sized";

        var made = Created([], schema);
        var pure = schema.Replace("function size", "@pure function size", StringComparison.Ordinal);
        var altered = Created([made, rows], pure);

        await Assert.That(altered).Contains("alter @pure function size(value: Int): Int = \"abs\"");

        await Assert.That(Created([made, rows, altered], pure)).DoesNotContain("size");
        await Assert.That(Created([], pure)).Contains("create @pure function size(");

        // It goes as it came.
        await Assert
            .That(Created([made, rows, altered], schema))
            .Contains("alter function size(value: Int): Int = \"abs\"");

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        const string definition = "SELECT pg_get_viewdef('shop.sized'::regclass)";

        await AppliesAsync(postgres, made, rows);
        await sqlite.AppliesAsync(made, rows);

        await Assert
            .That(string.Join("\n", await postgres.RowsAsync(definition)))
            .Contains("MATERIALIZED");

        await Assert.That(await postgres.RowsAsync(query)).IsEquivalentTo(["1|5|4"]);

        await AppliesAsync(postgres, made, rows, altered);
        await sqlite.AppliesAsync(made, rows, altered);

        await Assert
            .That(string.Join("\n", await postgres.RowsAsync(definition)))
            .DoesNotContain("MATERIALIZED");

        await Assert.That(await postgres.RowsAsync(query)).IsEquivalentTo(["1|5|4"]);

        foreach (
            var status in new[]
            {
                await IndexDrift.StatusAsync(postgres, made, rows, altered),
                await IndexDrift.StatusAsync(sqlite, made, rows, altered),
            }
        )
        {
            await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
            await Assert.That(status.Warnings).IsEmpty();
        }
    }

    [Test]
    public async Task A_script_makes_the_views_that_apply_makes()
    {
        var made = Created([], Schema);
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        await postgres.ExecuteAsync(ScriptOf(Directory(made, Rows)));

        await Assert
            .That(await sqlite.RunScriptAsync(ScriptOf(SqliteDirectory(made, Rows))))
            .IsEmpty();

        await Assert.That(await RowsAsync(postgres, sqlite, "again")).IsEqualTo("1|ab");

        // Its rows are those of its last refresh, which SQLite has none of.
        await postgres.ExecuteAsync("REFRESH MATERIALIZED VIEW shop.kept");
        await Assert.That(await RowsAsync(postgres, sqlite, "kept")).IsEqualTo("1|ab, 2|none");
    }

    // Three rows, two values: the call gives one for each row.
    [Test]
    [Arguments("", "2")]
    [Arguments("function distinct(value: Int): Int = \"abs\"\n", "3")]
    public async Task Distinct_is_the_call_only_where_the_schema_declares_it(
        string function,
        string count
    )
    {
        var made = Created(
            [],
            $"module shop\n{function}entity Sale {{ id: Int @primary; at: Int }}\n"
                + "view Counted { from s in Sale where s.id == 1 select { s.id; n = count(from t in Sale select distinct(t.at)) } }"
        );

        const string rows = """
            module shop
            insert Sale s { s.id = 1; s.at = 5 }
            insert Sale s { s.id = 2; s.at = 5 }
            insert Sale s { s.id = 3; s.at = 7 }
            """;

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, made, rows);
        await sqlite.AppliesAsync(made, rows);

        await Assert.That(await RowsAsync(postgres, sqlite, "counted")).IsEqualTo($"1|{count}");
    }

    [Test]
    public async Task A_baseline_and_status_compare_the_call()
    {
        string[] texts = [Declared, "create " + Query];
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, texts);
        await sqlite.AppliesAsync(texts);

        await postgres.ExecuteAsync(
            "DROP TABLE goodb.migration_history; DROP VIEW shop.folded; "
                + "CREATE VIEW shop.folded (code) WITH (security_invoker = true) AS SELECT upper(code) FROM shop.sale"
        );

        var report = await new MigrationRecorder(
            Directory(texts),
            postgres.DataSource,
            "1"
        ).BaselineAsync(through: 2);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes.Single()).Contains("another query");

        await sqlite.ExecuteAsync(
            "DROP VIEW \"shop.folded\"; CREATE VIEW \"shop.folded\" (\"code\") AS SELECT upper(code) FROM \"shop.sale\""
        );

        foreach (
            var status in new[]
            {
                await IndexDrift.StatusAsync(postgres, texts),
                await IndexDrift.StatusAsync(sqlite, texts),
            }
        )
        {
            await Assert.That(status.Divergences).IsEmpty();
            await Assert.That(status.Warnings.Single()).Contains("another query");
        }
    }

    [Test]
    [Arguments("", null)]
    [Arguments("module shop; alter function fold(value: String): String = \"upper\"", "ORM691")]
    public async Task A_view_is_adopted_with_the_call_that_it_has(string change, string? code)
    {
        string[] texts = [Declared, "create " + Query, Left, change, "adopt " + Query];
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var ofPostgres = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            Directory(texts)
        );

        var ofSqlite = await sqlite.ApplyAsync(texts);

        await Assert.That(ofPostgres.Refusal?.Code).IsEqualTo(code);
        await Assert.That(ofSqlite.Refusal?.Code).IsEqualTo(code);
    }

    // What 'ORM688' says to write counts what the parentheses counted: 0, 0 and 6. Without them it is 0, -5 and -8 (#346).
    [Test]
    public async Task The_value_that_a_let_names_is_the_one_that_was_in_parentheses()
    {
        static string View(string name, string selected) =>
            $"create view {name} {{ from s in Sale where s.id == 1 select {{ s.id; n = count(from t in Sale {selected}) }} }}\n";

        var views =
            "module shop\n"
            + View("Written", "select distinct (t.at - 5) * t.id")
            + "create function distinct(value: Int): Int = \"abs\"\n"
            + View("Named", "let value = (t.at - 5) * t.id select distinct value");

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, Sales, SaleRows, views);
        await sqlite.AppliesAsync(Sales, SaleRows, views);

        await Assert.That(await RowsAsync(postgres, sqlite, "written")).IsEqualTo("1|2");
        await Assert.That(await RowsAsync(postgres, sqlite, "named")).IsEqualTo("1|2");
    }

    // A file of before the call was read, over a function that takes no such value, is the distinct values that it was.
    [Test]
    public async Task Distinct_of_a_value_that_the_function_does_not_take_is_distinct_values()
    {
        const string view = """
            module shop
            create function distinct(value: String): String = "lower"
            create view Counted { from s in Sale where s.id == 1 select { s.id; n = count(from t in Sale select distinct (t.at)) } }
            """;

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, Sales, SaleRows, view);
        await sqlite.AppliesAsync(Sales, SaleRows, view);

        await Assert.That(await RowsAsync(postgres, sqlite, "counted")).IsEqualTo("1|2");
    }

    // The way out that the release notes give: the database has the distinct values of an earlier version, and the same file
    // is read as the call now.
    [Test]
    public async Task A_view_that_is_dropped_and_created_is_the_call_that_the_migrations_read()
    {
        const string query =
            "view Counted { from s in Sale where s.id == 1 select { s.id; n = count(from t in Sale select distinct (t.at)) } }";

        string[] texts =
        [
            Sales,
            SaleRows,
            $"module shop\ncreate function distinct(value: Int): Int = \"abs\"\ncreate {query}",
        ];

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, texts);
        await sqlite.AppliesAsync(texts);

        const string distinct =
            "SELECT s.id, (SELECT count(*) FROM (SELECT DISTINCT t.at FROM {0} AS t) AS q) AS n FROM {0} AS s WHERE s.id = 1";

        await postgres.ExecuteAsync(
            "CREATE OR REPLACE VIEW shop.counted (id, n) WITH (security_invoker = true) AS "
                + distinct
                    .Replace("{0}", "shop.sale", StringComparison.Ordinal)
                    .Replace("count(*)", "count(*)::integer", StringComparison.Ordinal)
        );

        await sqlite.ExecuteAsync(
            "DROP VIEW \"shop.counted\"; CREATE VIEW \"shop.counted\" (\"id\", \"n\") AS "
                + distinct.Replace("{0}", "\"shop.sale\"", StringComparison.Ordinal)
        );

        await Assert.That(await RowsAsync(postgres, sqlite, "counted")).IsEqualTo("1|2");

        string[] again = [.. texts, $"module shop\ndrop view Counted\ncreate {query}"];
        await AppliesAsync(postgres, again);
        await sqlite.AppliesAsync(again);

        await Assert.That(await RowsAsync(postgres, sqlite, "counted")).IsEqualTo("1|3");
    }

    // The rows of a view, which are the same on both.
    private static async Task<string> RowsAsync(
        AppliedDatabase postgres,
        SqliteAppliedDatabase sqlite,
        string view
    )
    {
        var rows = await postgres.RowsAsync($"SELECT * FROM shop.{view} ORDER BY id");

        await Assert
            .That(await sqlite.RowsAsync($"SELECT * FROM \"shop.{view}\" ORDER BY id"))
            .IsEquivalentTo(rows);

        return string.Join(", ", rows);
    }

    private static async Task AppliesAsync(AppliedDatabase database, params string[] texts)
    {
        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(texts)
        );

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    private static string ScriptOf(PreparedDirectory directory) =>
        MigrationScript.Write(directory.Sequence, "1", allowDestructive: true).Script!;

    private static string Created(IReadOnlyList<string> migrations, string schema)
    {
        var project = DeclaredSchema.Read(
            [new SchemaSource("schema/shop.goql", schema, "snake_case")],
            NamingConvention.SnakeCase
        );

        var history = migrations
            .Select((x, i) => MigrationParser.Parse($"migrations/{i + 1:D4}_m.goml", x))
            .ToList();

        return ClosedPlan
            .Of(
                history,
                MigrationReplay.Run(history, NamingConvention.SnakeCase).Final,
                SchemaShape.Of(project.Modules, NamingConvention.SnakeCase),
                NamingConvention.SnakeCase,
                []
            )
            .Text;
    }
}
