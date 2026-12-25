using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 036: what is wrong with something written in a file is reported where it is written.
public sealed class DiagnosticPositionTests
{
    private const string Schema = """
        module shop;

        abstract entity Named {
          name: String;
        }

        trait Audited {
          note: String?;
        }

        entity Product {
          @primary id: Int;
          name: String;
          price: Int;
          created: DateTime?;
        }
        """;

    [Test]
    [Arguments("ORM010", "query q() { from p in Missing select p }", "Missing")]
    [Arguments("ORM324", "query q() { from p in Audited select p }", "Audited")]
    [Arguments("ORM010", "mutation m() { delete Missing p where p.id == 1 }", "Missing")]
    [Arguments(
        "ORM010",
        "mutation m() { with x = (delete Missing p where p.id == 1) delete Product q where q.id == x }",
        "Missing"
    )]
    [Arguments(
        "ORM011",
        "mutation m() { insert Product p { p.name = \"a\", p.price = 1, p.id = 1, p.colour = 2 } }",
        "colour"
    )]
    [Arguments(
        "ORM026",
        "mutation m() { insert Product p { p.id = 1, p.name = \"a\" } }",
        "Product"
    )]
    [Arguments(
        "ORM028",
        "mutation m() { insert Product p { p.id = 1, p.name = \"a\", p.name = \"b\", p.price = 1 } }",
        "name"
    )]
    [Arguments("ORM059", "mutation m(x: Int) { update Product p where p.id == x set { } }", "m")]
    [Arguments(
        "ORM048",
        "mutation m(at: LocalDateTime) { update Product p where p.id == 1 set { p.created = at } }",
        "at"
    )]
    [Arguments(
        "ORM054",
        "entity ProductGroup { @primary id: Int; }\ngroup product { query q() { from p in Product select p } }",
        "product"
    )]
    [Arguments("ORM055", "group dialect { query q() { from p in Product select p } }", "dialect")]
    public async Task A_diagnostic_is_where_the_thing_is_written(
        string id,
        string unit,
        string written
    )
    {
        var text = Schema + "\n\n" + unit + "\n";

        var found = Run(new TestAdditionalText("schema/shop.goql", text))
            .Where(x => x.Id == id)
            .ToList();

        await Assert.That(found).IsNotEmpty();

        foreach (var diagnostic in found)
        {
            await Assert.That(Written(diagnostic, text)).IsEqualTo(written);
        }
    }

    [Test]
    [Arguments("ORM013", "module shop;\n\nentity A {\n  @primary id: Int;\n}\n", "A")]
    [Arguments(
        "ORM100",
        "@schema(\"other\") module shop;\n\nentity B {\n  @primary id: Int;\n}\n",
        "shop"
    )]
    [Arguments("ORM131", "module shop;\n\nentity ABinding {\n  @primary id: Int;\n}\n", "A")]
    public async Task A_clash_of_two_files_is_at_a_name(string id, string second, string written)
    {
        var first = "module shop;\n\nentity A {\n  @primary id: Int;\n}\n";

        var found = Run(
                new TestAdditionalText("schema/a.goql", first),
                new TestAdditionalText("schema/b.goql", second)
            )
            .Where(x => x.Id == id)
            .ToList();

        await Assert.That(found).IsNotEmpty();

        foreach (var diagnostic in found)
        {
            var path = diagnostic.Location.GetLineSpan().Path;
            var text = path.EndsWith("a.goql", System.StringComparison.Ordinal) ? first : second;

            await Assert.That(Written(diagnostic, text)).IsEqualTo(written);
        }
    }

    [Test]
    [Arguments("query q() { from p in Twice select p }")]
    [Arguments("mutation m() { delete Twice p where p.id == 1 }")]
    public async Task An_ambiguous_entity_is_where_it_is_named(string unit)
    {
        var declaring = "module {0};\n\nentity Twice {{\n  @primary id: Int;\n}}\n";
        var text = "module c;\n\n" + unit + "\n";

        var found = Run(
                new TestAdditionalText(
                    "schema/a.goql",
                    string.Format(System.Globalization.CultureInfo.InvariantCulture, declaring, "a")
                ),
                new TestAdditionalText(
                    "schema/b.goql",
                    string.Format(System.Globalization.CultureInfo.InvariantCulture, declaring, "b")
                ),
                new TestAdditionalText("schema/c.goql", text)
            )
            .Where(x => x.Id == "ORM043")
            .ToList();

        await Assert.That(found.Count).IsEqualTo(1);
        await Assert.That(Written(found[0], text)).IsEqualTo("Twice");
    }

    private static string Written(Diagnostic diagnostic, string text) =>
        text.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);

    private static System.Collections.Immutable.ImmutableArray<Diagnostic> Run(
        params TestAdditionalText[] files
    ) =>
        GeneratorTestHarness
            .CreateDriver(files)
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Results[0]
            .Diagnostics;
}
