using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A collection of values that is refused (037) is told once, at the type that is wrong: the units that use the member
/// say nothing that only follows from it.
/// </summary>
public sealed class RefusedValueCollectionTests
{
    private const string Uses = """
        query named(id: Long) { from p in Product where p.id == id select { p.values } }
        query having(value: String) { from p in Product where p.values.Contains(value) select p }
        mutation add(id: Long, value: String) {
          update Product p where p.id == id set { p.values += value }
        }
        mutation create(id: Long) { insert Product p { p.id = id } }
        """;

    [Test]
    [Arguments("Set<Double>", "ORM330")]
    [Arguments("Map<Double, String>", "ORM330")]
    [Arguments("Set<Code>", "ORM331")]
    [Arguments("Set<String>?", "ORM333")]
    [Arguments("Set<strin>", "ORM003")]
    public async Task The_units_that_use_the_member_say_nothing(string type, string id)
    {
        var diagnostics = Filled.DiagnosticsOfTwoFiles(Schema(type), Uses);

        await Assert.That(diagnostics.Select(x => x[..6])).IsEquivalentTo([id]);
    }

    [Test]
    public async Task The_units_are_right_when_the_member_is()
    {
        await Assert.That(Filled.DiagnosticsOfTwoFiles(Schema("Set<String>"), Uses)).IsEmpty();
    }

    [Test]
    public async Task A_unit_that_uses_the_entity_through_what_extends_it_says_nothing()
    {
        const string Schema = """
            module app;
            abstract entity Tagged { values: Set<Double>; }
            entity Product extending Tagged { id: Long @primary; }
            """;

        var diagnostics = Filled.DiagnosticsOfTwoFiles(Schema, Uses);

        await Assert.That(diagnostics.Select(x => x[..6])).IsEquivalentTo(["ORM330"]);
    }

    [Test]
    [Arguments("Map<Double, String>", "Double")]
    [Arguments("Map<String, Double>", "Double")]
    [Arguments("Map<Double, Float>", "Double", "Float")]
    [Arguments("Map<Code, String>", "Code")]
    [Arguments("Map<strin, String>", "strin")]
    [Arguments("Set<Double>", "Double")]
    [Arguments("Rates", "Rates")]
    public async Task The_place_of_a_member_is_the_type_that_is_wrong(
        string type,
        params string[] places
    )
    {
        await Assert.That(PlacesIn(Schema(type))).IsEquivalentTo(places);
    }

    [Test]
    [Arguments("Map<Double, String>", "Double")]
    [Arguments("Map<String, Double>", "Double")]
    [Arguments("Set<Double>", "Double")]
    [Arguments("Rates", "Rates")]
    [Arguments("optional Set<String>", "Set")]
    public async Task The_place_of_a_parameter_is_the_type_that_is_wrong(string type, string place)
    {
        var text = $$"""
            module app;
            alias Rates = Map<Double, String>;
            entity Product { id: Long @primary; }
            query all(values: {{type}}) { from p in Product select p }
            """;

        await Assert.That(PlacesIn(text)).IsEquivalentTo([place]);
    }

    [Test]
    [Arguments("Set<Foo>")]
    [Arguments("Set<Str>")]
    [Arguments("Set<string>")]
    [Arguments("List<Foo>", "ORM001")]
    [Arguments("Map<String, Product>")]
    [Arguments("Map<Product, String>")]
    [Arguments("Set<Code>")]
    [Arguments("Set<Float>")]
    public async Task A_parameter_of_a_type_that_is_none_is_told_once(
        string type,
        string id = "ORM330"
    )
    {
        var diagnostics = Filled.DiagnosticsOfTwoFiles(
            Schema("Set<String>"),
            $"mutation add(id: Long, more: {type}) {{ "
                + "update Product p where p.id == id set { p.values = more } }"
        );

        await Assert.That(diagnostics.Select(x => x[..6])).IsEquivalentTo([id]);
    }

    private static string Schema(string type) =>
        $$"""
            module app;
            scalar Code extending String @max_length(3);
            alias Rates = Map<Double, String>;
            entity Product {
              id: Long @primary;
              values: {{type}};
            }
            """;

    private static IReadOnlyList<string> PlacesIn(string text) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", text))
                .RunGenerators(CSharpCompilation.Create("Refused"))
                .GetRunResult()
                .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
                .Select(x => x.Location.SourceSpan)
                .Select(x => text.Substring(x.Start, x.Length)),
        ];
}
