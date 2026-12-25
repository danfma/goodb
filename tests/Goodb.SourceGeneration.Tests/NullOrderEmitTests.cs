using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// 016 FR-027: PostgreSQL states where NULL goes, for a key that can be NULL and for no other one.
public sealed class NullOrderEmitTests
{
    private const string Schema = """
        module catalog;

        entity Crate {
          id: Uuid { constraint primary; }
          name: String;
          rank: Int?;
          contents: Set<CrateItem>;
        }

        entity CrateItem {
          id: Uuid { constraint primary; }
          label: String;
          crate: Crate;
        }

        query flat() {
          from c in Crate
          order by c.rank, c.name descending
          select c
        }

        query paged_shape() {
          from c in Crate
          order by c.rank descending, c.name
          take 2
          select c { name, contents: { label } }
        }
        """;

    [Test]
    public async Task Postgres_places_null_only_for_a_key_that_can_be_null()
    {
        var generated = Run();

        await Assert.That(generated).Contains("ORDER BY \"rank\" ASC NULLS FIRST, \"name\" DESC");
        await Assert.That(generated).DoesNotContain("\"name\" DESC NULLS");
    }

    [Test]
    public async Task Sqlite_keeps_its_own_order()
    {
        var generated = Run();

        await Assert.That(generated).Contains("ORDER BY \"rank\" ASC, \"name\" DESC");
    }

    [Test]
    public async Task Both_levels_of_a_paged_shape_place_null()
    {
        var generated = Run();
        const string order = "ORDER BY \"c\".\"rank\" DESC NULLS LAST, \"c\".\"name\" ASC";

        await Assert.That(generated.Split(order).Length - 1).IsEqualTo(2);
    }

    private static string Run()
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/catalog.goql", Schema)
        );

        var run = driver.RunGenerators(CSharpCompilation.Create("Tests"));
        var sources = run.GetRunResult().Results.SelectMany(r => r.GeneratedSources);

        return string.Join("\n", sources.Select(s => s.SourceText.ToString()));
    }
}
