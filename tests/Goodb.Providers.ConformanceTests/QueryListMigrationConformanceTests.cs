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

/// <summary>
/// A view that is a list of queries (128), in the migrations of both databases: one that was applied with the form of 098
/// goes on being read, and the schema that was converted asks for one change of text.
/// </summary>
public sealed class QueryListMigrationConformanceTests
{
    private const string Tables = """
        module shop
        entity Payment { id: Int @primary; amount: Decimal; code: String @postgres::column_type("varchar(20)") }
        entity Refund { id: Int @primary; amount: Decimal; code: String @postgres::column_type("varchar(20)") }

        """;

    private const string Reader =
        "view Dear { from m in Move where m.amount > 5 select { m.id } }\n";

    private const string Former =
        "view Move { from e in (from p in Payment order by p.id take 1 select { p.id; p.amount; p.code }) also (from r in Refund select { r.id; r.amount; r.code }) select { e.id; e.amount; e.code } }\n";

    private const string Converted =
        "view Move { from e in (from p in Payment order by p.id take 1 select { p.id; p.amount; p.code } also from r in Refund select { r.id; r.amount; r.code }) select { e.id; e.amount; e.code } }\n";

    private const string Alone =
        "view Move { from p in Payment order by p.id take 1 select { p.id; p.amount; p.code } also from r in Refund select { r.id; r.amount; r.code } }\n";

    private const string Rows = """
        module shop
        insert Payment p { p.id = 1; p.amount = 9.5; p.code = "a" }
        insert Payment p { p.id = 2; p.amount = 7; p.code = "b" }
        insert Refund r { r.id = 3; r.amount = 1.5; r.code = "c" }
        """;

    private const string Expected = "1|9.5|a, 3|1.5|c";

    private const string Oids =
        "SELECT string_agg(c.oid::text, ',' ORDER BY c.relname) FROM pg_class c WHERE c.relname IN ('move', 'dear')";

    [Test]
    public async Task A_converted_view_is_altered_once_and_the_database_keeps_it()
    {
        var former = Created([], Tables) + "\nmodule shop\ncreate " + Former + "create " + Reader;

        var altered = Created([former, Rows], Tables + Converted + Reader);

        await Assert.That(altered).Contains("alter view Move");
        await Assert.That(altered).DoesNotContain("Dear");
        await Assert.That(altered).DoesNotContain("drop");

        await Assert.That(Created([former, Rows, altered], Tables + Converted + Reader)).IsEmpty();

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, former, Rows);
        await sqlite.AppliesAsync(former, Rows);
        await Assert.That(await RowsAsync(postgres, sqlite, "move")).IsEqualTo(Expected);

        var before = await postgres.RowsAsync(Oids);
        await AppliesAsync(postgres, former, Rows, altered);
        await sqlite.AppliesAsync(former, Rows, altered);

        await Assert.That(await postgres.RowsAsync(Oids)).IsEquivalentTo(before);
        await Assert.That(await RowsAsync(postgres, sqlite, "move")).IsEqualTo(Expected);

        // Written by hand with nothing around it, its SQL is another, and what reads it is made again with it.
        var simpler = Created([former, Rows, altered], Tables + Alone + Reader);
        string[] texts = [former, Rows, altered, simpler];

        await Assert.That(simpler).Contains("alter view Move");
        await Assert.That(Created(texts, Tables + Alone + Reader)).IsEmpty();

        await AppliesAsync(postgres, texts);
        await sqlite.AppliesAsync(texts);

        await Assert.That(await RowsAsync(postgres, sqlite, "move")).IsEqualTo(Expected);
        await Assert.That(await RowsAsync(postgres, sqlite, "dear")).IsEqualTo("1");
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
