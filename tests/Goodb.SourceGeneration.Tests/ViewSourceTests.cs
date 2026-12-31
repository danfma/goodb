using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What is generated of a <c>view</c>: its class, what creates it, and the units that read it (099).</summary>
public sealed class ViewSourceTests
{
    private const string Policed = """
        session tenant: Uuid
        entity Note {
          id: Int @primary
          tenant: Uuid
          text: String
          rules { postgres::policy(tenant == session::tenant) }
        }
        view Card { from n in Note select { n.id; n.text } }
        view Excerpt { from c in Card select { c.text } }
        """;

    [Test]
    public async Task Its_class_has_no_key()
    {
        var source = UnitRun.Generated(
            "view Titles { from a in Article select { a.title; a.price; a.writer; a.rating } }"
        );

        await Assert.That(source).Contains("public partial class Titles\n");
        await Assert.That(source).Contains("public required decimal Price { get; init; }");
        await Assert.That(source).Contains("public double? Rating { get; init; }");
        await Assert.That(source).Contains("public required AuthorKey Writer { get; init; }");
        await Assert.That(source).DoesNotContain("TitlesKey");
    }

    [Test]
    public async Task A_reference_to_another_module_has_the_key_type_of_that_module()
    {
        var generated = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/stock.goql",
                    "module stock\n\nentity Item { id: Int @primary }"
                ),
                new TestAdditionalText(
                    "schema/places.goql",
                    "module places\n\nentity Place { id: Int @primary; kept: stock.Item }\nview Stay { from p in Place select { p.id; p.kept } }"
                ),
                new TestAdditionalText(
                    "schema/apart.goql",
                    "module apart\n\nview Seen { from p in places.Place select { p.id; p.kept } }"
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        var source = string.Join("\n", generated.GeneratedTrees.Select(x => x.ToString()));
        var classes = source.Split("required global::Schema.Stock.ItemKey Kept").Length - 1;

        await Assert.That(generated.Diagnostics).IsEmpty();
        // Those of the entity and of both views.
        await Assert.That(classes).IsEqualTo(3);
    }

    [Test]
    public async Task Its_binding_creates_it_in_each_database()
    {
        var source = UnitRun.Generated(
            "view Lengthy { from a in Article where a.title == \"it's\" && a.words > 3 select { a.title } }"
        );

        await Assert.That(source).Contains("EntityBindings.RegisterView(Instance);");
        await Assert
            .That(source)
            .Contains(
                "CREATE VIEW \"app\".\"lengthy\" (\"title\") WITH (security_invoker = true) AS SELECT"
            );
        await Assert.That(source).Contains("CREATE VIEW \"app.lengthy\" (\"title\") AS SELECT");
        await Assert.That(source).Contains("= 'it''s'");
        await Assert
            .That(source)
            .Contains("WHERE oid = to_regclass('\"app\".\"lengthy\"') AND relkind = 'v'");
        await Assert
            .That(source)
            .Contains("WHERE type = 'view' AND name = 'app.lengthy' COLLATE NOCASE");
        await Assert
            .That(source)
            .DoesNotContain("CREATE SCHEMA IF NOT EXISTS \"app\"; CREATE VIEW");
    }

    [Test]
    public async Task Its_binding_names_the_views_that_it_reads()
    {
        var source = UnitRun.Generated(Policed);

        await Assert.That(source).Contains("ReadsViews => [];");
        await Assert.That(source).Contains("CardBinding.Instance];");
    }

    [Test]
    public async Task A_unit_over_it_names_the_policies_of_what_it_reads()
    {
        var source = UnitRun.Generated($"{Policed}\nquery q() {{ from t in Excerpt select t }}");

        await Assert
            .That(source)
            .Contains("RequirePolicies([global::Schema.App.NoteBinding.Policed]);");
        await Assert
            .That(source)
            .Contains(
                "PolicedTables = [global::Schema.App.NoteBinding.Policed], PolicedViews = [\"\\\"app\\\".\\\"excerpt\\\"\", \"\\\"app\\\".\\\"card\\\"\"]"
            );
    }

    [Test]
    public async Task A_unit_over_the_table_names_no_view()
    {
        var source = UnitRun.Generated($"{Policed}\nquery q() {{ from n in Note select n }}");

        await Assert.That(source).Contains("PolicedTables = ");
        await Assert.That(source).DoesNotContain("PolicedViews");
    }
}
