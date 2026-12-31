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
