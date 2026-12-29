using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// An empty shape of a query with <c>from</c>, an entity or a trait named as a value type, and an empty list beside a
/// value that may be missing (#65).
/// </summary>
public sealed class EmptyShapeAndValueTypeNameTests
{
    [Test]
    [Arguments("query q() { from a in Article select { } }")]
    [Arguments("query q() { from a in Article select distinct { } }")]
    [Arguments("query q() { from a in Article select { } into App.Row }")]
    [Arguments(
        "query q() { from a in Article let n = (from b in Article select { }).Count() select a { title } }"
    )]
    [Arguments("query q() { from a in Article select a { } }")]
    public async Task An_empty_shape_is_refused(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).Contains("at least one member");
    }

    [Test]
    public async Task The_empty_projection_says_what_to_write()
    {
        var diagnostics = UnitRun.Diagnostics("query q() { from a in Article select { } }");

        await Assert.That(diagnostics.Single()).Contains("write 'select a'");
    }

    [Test]
    [Arguments("entity Decimal { id: Int @primary; }", "entity", "Decimal")]
    [Arguments("abstract entity String { id: Int; }", "entity", "String")]
    [Arguments("external entity Uuid { id: Int @primary; }", "entity", "Uuid")]
    [Arguments("trait Int { x: Int; }", "trait", "Int")]
    public async Task A_declaration_named_as_a_value_type_is_refused(
        string declaration,
        string what,
        string name
    )
    {
        var diagnostics = UnitRun.Diagnostics(declaration);

        await Assert
            .That(diagnostics.Where(x => x.StartsWith("ORM323", StringComparison.Ordinal)))
            .HasSingleItem();
        await Assert
            .That(diagnostics[0])
            .Contains($"The {what} '{name}' has the name of a type of the language");
        await Assert.That(diagnostics.Length).IsEqualTo(1);
    }

    [Test]
    [Arguments("i.done = i.n in []")]
    [Arguments("i.done = i.n not in []")]
    public async Task An_empty_list_is_never_missing(string assignment)
    {
        var diagnostics = UnitRun.Diagnostics(
            $$"""
            entity Item { id: Int @primary; n: Int?; done: Bool; }
            mutation m() { update Item i where i.id == 1 set { {{assignment}} } }
            """
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_list_with_values_is_missing_as_its_operand_is()
    {
        var diagnostics = UnitRun.Diagnostics(
            """
            entity Item { id: Int @primary; n: Int?; done: Bool; }
            mutation m() { update Item i where i.id == 1 set { i.done = i.n in [1] } }
            """
        );

        await Assert.That(diagnostics.Single()).StartsWith("ORM065");
    }
}
