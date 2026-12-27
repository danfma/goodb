using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.Migrations.Tests.Authoring;
using Goodb.SourceGeneration.Emit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 049: what <c>migration create</c> suggests about an entity that goes to another module, taken out of its comment and
/// applied over rows. The table stays, with what is in it.
/// </summary>
public sealed class SuggestionConformanceTests
{
    private const string Keep = "entity Keep { id: Int @primary; }";
    private const string Visit = "entity Visit { id: Int @primary; }";
    private const string InA = "module a @schema(\"public\"); ";
    private const string InB = "module b @schema(\"public\"); ";

    private const string Both =
        "create module a @schema(\"public\"); create " + Keep + " create " + Visit;

    private const string KeptModule =
        "module a; keep entity Visit; keep entity Keep; keep module a;";

    private const string Referring =
        "create module a @schema(\"public\"); create entity Keep { id: Int @primary; visit: Visit?; } create "
        + Visit;

    public static IEnumerable<Func<(string[] Migrations, string[] Project)>> Moves() =>
        AllMoves().Select(x => (Func<(string[] Migrations, string[] Project)>)(() => x));

    private static IEnumerable<(string[] Migrations, string[] Project)> AllMoves()
    {
        // To another module, there and back, and under another name over the same table.
        yield return ([Both], [InA + Keep, InB + Visit]);

        yield return (
            [Both, "create module b @schema(\"public\"); rename entity a.Visit to b.Visit;"],
            [InA + Keep + Visit]
        );

        yield return (
            [Both],
            [InA + Keep, InB + "@table(\"visit\") entity Meeting { id: Int @primary; }"]
        );

        // Kept, with its module or without it.
        yield return ([Both, "module a; keep entity Visit;"], [InA + Keep, InB + Visit]);
        yield return ([Both, KeptModule], [InB + Keep + Visit]);

        // A module under another name, with a reference inside of it.
        yield return (
            [Referring],
            [InB + "entity Keep { id: Int @primary; visit: Visit?; } " + Visit]
        );

        // Under what another module refers to.
        yield return (
            [Referring.Replace("Keep {", "Keep { note: Int?;")],
            [InA + "entity Keep { note: Int?; id: Int @primary; visit: b.Visit?; }", InB + Visit]
        );
    }

    [Test]
    [MethodDataSource(nameof(Moves))]
    public async Task A_suggestion_is_applied_over_rows_on_postgresql(
        string[] migrations,
        string[] project
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(migrations));

        await database.ExecuteAsync(
            "INSERT INTO public.visit (id) VALUES (7), (8); INSERT INTO public.keep (id) VALUES (1)"
        );

        var report = await applier.ApplyAsync(Directory(Taken(migrations, project)));

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Applied.Count).IsEqualTo(1);

        await Assert
            .That(await database.RowsAsync("SELECT id FROM public.visit ORDER BY id"))
            .IsEquivalentTo(["7", "8"]);

        await Assert
            .That(await database.RowsAsync("SELECT id FROM public.keep"))
            .IsEquivalentTo(["1"]);
    }

    [Test]
    [MethodDataSource(nameof(Moves))]
    public async Task A_suggestion_is_applied_over_rows_on_sqlite(
        string[] migrations,
        string[] project
    )
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(migrations);

        // The names of the tables are those of the entities, with no module: '@schema' is "public" in each.
        await database.ExecuteAsync(
            "INSERT INTO \"public.visit\" (id) VALUES (7), (8); INSERT INTO \"public.keep\" (id) VALUES (1)"
        );

        var report = await database.ApplyAsync(Taken(migrations, project));

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Applied.Count).IsEqualTo(1);

        var visit = project.Any(x => x.Contains("@table", StringComparison.Ordinal))
            ? "visit"
            : "public.visit";

        await Assert
            .That(await database.RowsAsync($"SELECT id FROM \"{visit}\" ORDER BY id"))
            .IsEquivalentTo(["7", "8"]);

        await Assert
            .That(await database.RowsAsync("SELECT id FROM \"public.keep\""))
            .IsEquivalentTo(["1"]);
    }

    // The migrations with that of 'create' behind them, as a person leaves it who takes what it suggests.
    private static string[] Taken(string[] migrations, string[] project)
    {
        var declared = DeclaredSchema.Read(
            [.. project.Select((x, i) => new SchemaSource($"schema/f{i}.goql", x, "snake_case"))],
            NamingConvention.SnakeCase
        );

        var text = MigrationPlanner
            .Plan(
                Directory(migrations).Directory.Replayed.Final,
                SchemaShape.Of(declared.Modules, NamingConvention.SnakeCase),
                NamingConvention.SnakeCase,
                []
            )
            .Text;

        return [.. migrations, TakenSuggestions.Of(text)];
    }
}
