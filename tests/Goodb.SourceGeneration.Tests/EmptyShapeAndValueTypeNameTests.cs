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
        "query q() { from a in Article let n = count(from b in Article select { }); select a { title } }"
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
    [Arguments("mutation m() { delete Article a where a.title == \"x\" returning one { } }")]
    [Arguments(
        "mutation m(id: Uuid) { insert Author a { a.id = id; a.name = \"x\" } returning { } }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Author a where a.id == id set { a.name = \"y\" } returning one { } }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { with x = (insert Author a { a.id = id; a.name = \"x\" } returning { }); delete Article b where b.title == \"x\" }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { with x = (update Author a where a.id == id set { a.name = \"y\" } returning one { }); delete Article b where b.title == \"x\" }"
    )]
    [Arguments(
        "mutation m() { with x = (delete Article a where a.title == \"x\" returning one { }); delete Article b where b.title == \"x\" }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Author a matched by a.id == id { a.name = \"y\" } else insert same returning { } }"
    )]
    [Arguments(
        "mutation m() { atomic { delete Article a where a.title == \"x\" returning one { } } }"
    )]
    [Arguments(
        "record Row { id: Uuid; name: String } mutation m(rows: List<Row>) { insert Author a from row in rows { a.id = row.id; a.name = row.name } returning { } }"
    )]
    public async Task An_empty_returning_projection_is_refused(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM001 '}':");
        await Assert.That(diagnostics[0]).Contains("at least one member");
        await Assert.That(diagnostics[0]).Contains("write 'returning a'");
    }

    [Test]
    public async Task Returning_alias_before_empty_braces_stays_refused()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m() { delete Article a where a.title == \"x\" returning one a { } }"
        );

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith("ORM001 ");
    }

    [Test]
    [Arguments("entity Decimal { id: Int @primary }", "entity", "Decimal")]
    [Arguments("abstract entity String { id: Int }", "entity", "String")]
    [Arguments("external entity Uuid { id: Int @primary }", "entity", "Uuid")]
    [Arguments("trait Int { x: Int }", "trait", "Int")]
    public async Task A_declaration_named_as_a_value_type_is_refused(
        string declaration,
        string what,
        string name
    )
    {
        var diagnostics = UnitRun.Diagnostics(declaration);

        await Assert.That(diagnostics.Length).IsEqualTo(1);

        await Assert
            .That(diagnostics[0])
            .StartsWith(
                $"ORM323 '{name}': The {what} '{name}' has the name of a type of the language"
            );
    }

    [Test]
    [Arguments("i.done = i.n in []")]
    [Arguments("i.done = i.n not in []")]
    public async Task An_empty_list_is_never_missing(string assignment)
    {
        var diagnostics = UnitRun.Diagnostics(
            $$"""
            entity Item { id: Int @primary; n: Int?; done: Bool }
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
            entity Item { id: Int @primary; n: Int?; done: Bool }
            mutation m() { update Item i where i.id == 1 set { i.done = i.n in [1] } }
            """
        );

        await Assert.That(diagnostics.Single()).StartsWith("ORM065");
    }
}
