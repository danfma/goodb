using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 036: what is wrong with something written in a file is reported where it is written.
public sealed class DiagnosticPositionTests
{
    // The unit stands on the line after the schema and a blank line.
    private const int UnitLine = 18;

    private const string Schema = """
        module shop;

        abstract entity Named {
          name: String;
        }

        trait Audited {
          note: String?;
        }

        entity Product {
          id: Int @primary;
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
        "entity ProductGroup { id: Int @primary; }\ngroup product { query q() { from p in Product select p } }",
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
    [Arguments(
        "ORM058",
        "mutation m() { insert Product p { p.id = 1, p.name = \"a\", p.price = \"x\" } }",
        69,
        3
    )]
    [Arguments(
        "ORM058",
        "mutation m(t: String) { update Product p where p.id == 1 set { p.price = t } }",
        74,
        1
    )]
    [Arguments(
        "ORM048",
        "mutation m(at: LocalDateTime) { update Product p where p.id == 1 set { p.created = at } }",
        84,
        2
    )]
    [Arguments("ORM026", "mutation m() { insert Product p { p.id = 1, p.name = \"a\" } }", 23, 7)]
    [Arguments(
        "ORM026",
        "mutation m() { with x = (insert Product p { p.id = 1, p.name = \"a\" } returning p.id) delete Product q where q.id == x }",
        33,
        7
    )]
    [Arguments(
        "ORM028",
        "mutation m() { insert Product p { p.id = 1, p.name = \"a\", p.name = \"b\", p.price = 1 } }",
        61,
        4
    )]
    [Arguments(
        "ORM045",
        "mutation m() { with x = (insert Product p { p.id = 1, p.name = \"a\", p.price = 1 } returning p) delete Product q where q.id == 1 }",
        21,
        1
    )]
    [Arguments(
        "ORM044",
        "mutation m() { with x = (insert Product p { p.id = 1, p.name = \"a\", p.price = 1 } returning p.name) update Product q where q.id == 1 set { q.price = x } }",
        150,
        1
    )]
    [Arguments(
        "ORM011",
        "mutation m() { update Product p where p.id == 1 set { p.colour = 2 } }",
        57,
        6
    )]
    [Arguments("ORM010", "query q() { from p in Missing select p }", 23, 7)]
    [Arguments("ORM010", "mutation m() { delete Missing p where p.id == 1 }", 23, 7)]
    [Arguments("ORM055", "group dialect { query q() { from p in Product select p } }", 7, 7)]
    [Arguments(
        "ORM011",
        "query q() { from p in Product where (from o in Product select { o.nope }).Any() select p }",
        67,
        4
    )]
    public async Task A_diagnostic_of_a_unit_has_its_file_line_column_and_length(
        string id,
        string unit,
        int column,
        int length
    )
    {
        var text = Schema + "\n\n" + unit + "\n";

        var found = Run(new TestAdditionalText("schema/shop.goql", text))
            .Where(x => x.Id == id)
            .ToList();

        await Assert.That(found).IsNotEmpty();

        await Assert
            .That(Place(found[0]))
            .IsEqualTo($"schema/shop.goql {UnitLine}:{column}+{length}");
    }

    [Test]
    public async Task A_clash_of_the_schema_of_a_module_is_at_the_name_of_the_module()
    {
        var found = Run(
                new TestAdditionalText(
                    "schema/a.goql",
                    "module shop;\n\nentity A {\n  id: Int @primary;\n}\n"
                ),
                new TestAdditionalText(
                    "schema/b.goql",
                    "module shop @schema(\"other\");\n\nentity B {\n  id: Int @primary;\n}\n"
                )
            )
            .Single(x => x.Id == "ORM100");

        await Assert.That(Place(found)).IsEqualTo("schema/b.goql 1:25+4");
    }

    [Test]
    [Arguments("ORM013", "module shop;\n\nentity A {\n  id: Int @primary;\n}\n", "A")]
    [Arguments(
        "ORM100",
        "module shop @schema(\"other\");\n\nentity B {\n  id: Int @primary;\n}\n",
        "shop"
    )]
    [Arguments("ORM131", "module shop;\n\nentity ABinding {\n  id: Int @primary;\n}\n", "A")]
    public async Task A_clash_of_two_files_is_at_a_name(string id, string second, string written)
    {
        var first = "module shop;\n\nentity A {\n  id: Int @primary;\n}\n";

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
        var declaring = "module {0};\n\nentity Twice {{\n  id: Int @primary;\n}}\n";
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

    // Lines and columns counted from one, as an editor shows them.
    private static string Place(Diagnostic diagnostic)
    {
        var span = diagnostic.Location.GetLineSpan();
        var start = span.StartLinePosition;

        return $"{span.Path} {start.Line + 1}:{start.Character + 1}+{diagnostic.Location.SourceSpan.Length}";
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
