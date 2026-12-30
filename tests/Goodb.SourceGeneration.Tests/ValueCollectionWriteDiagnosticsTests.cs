using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What a mutation cannot do with a collection of values (037) is a build error that says why.</summary>
public sealed class ValueCollectionWriteDiagnosticsTests
{
    private const string Schema = """
        module app
        alias Labels = Set<String>
        entity Product {
          id: Long @primary
          name: String
          tags: Set<String>
          images: List<String>
          marks: Bag<Long>
          titles: Map<String, String>
        }
        """;

    [Test]
    [Arguments(
        "insert Product p { p.id = id; p.name = \"a\"; p.tags += text }",
        "insert has no row"
    )]
    [Arguments("update Product p where p.id == id set { p.tags = text }", "ORM058")]
    [Arguments("update Product p where p.id == id set { p.tags = \"a\" }", "takes a parameter")]
    [Arguments("update Product p where p.id == id set { p.tags = list }", "List<String>")]
    [Arguments("update Product p where p.id == id set { p.images = set }", "Set<String>")]
    [Arguments("update Product p where p.id == id set { p.images += set }", "Set<String>")]
    [Arguments("update Product p where p.id == id set { p.marks += text }", "Long")]
    [Arguments(
        "update Product p where p.id == id set { p.tags += p.name }",
        "parameter, a literal"
    )]
    [Arguments("update Product p where p.id == id set { p.tags += 1 }", "not a String")]
    [Arguments("update Product p where p.id == id set { p.titles += text }", "set an item with")]
    [Arguments("update Product p where p.id == id set { p.titles[text] += text }", "set with '='")]
    [Arguments("update Product p where p.id == id set { p.tags[text] = text }", "only a Map")]
    [Arguments("update Product p where p.id == id set { p.name[text] = text }", "only a Map")]
    [Arguments("update Product p where p.id == id set { p.titles[id] = text }", "Long")]
    [Arguments(
        "update Product p where p.id == id set { p.tags += text; p.tags -= text }",
        "ORM028"
    )]
    public async Task A_write_that_cannot_be_is_refused(string statement, string said)
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            "mutation m(id: Long, text: String, set: Set<String>, list: List<String>) "
                + $"{{ {statement} }}"
        );

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(string.Join('\n', diagnostics)).Contains(said);
    }

    [Test]
    [Arguments("Set<Float>", "ORM330")]
    [Arguments("Bag<Json>", "ORM330")]
    [Arguments("Map<Decimal, String>", "ORM330")]
    [Arguments("Map<String, Double>", "ORM330")]
    [Arguments("optional Set<String>", "ORM333")]
    public async Task A_parameter_that_no_collection_is_of_is_refused(string type, string id)
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            $"query q(x: {type}) {{ from p in Product select p }}"
        );

        await Assert.That(diagnostics.Count).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(id);
    }

    [Test]
    public async Task The_statements_compile_for_aliases_literals_and_bindings()
    {
        const string Units = """
            mutation add(id: Long, labels: Labels, marks: Bag<Long>, mark: Int) {
              update Product p where p.id == id set { p.tags = labels; p.images += "a"; p.marks += mark }
            }
            mutation copy(id: Long, other: Long) {
              with first = (insert Product p { p.id = id; p.name = "n" } returning p.id)
              update Product p where p.id == other set { p.marks += first }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }
}
