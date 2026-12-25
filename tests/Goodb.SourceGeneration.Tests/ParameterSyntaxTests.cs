using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Inputs are written <c>@name</c> (016, FR-010, FR-011, FR-022, FR-023).</summary>
public sealed class ParameterSyntaxTests
{
    [Test]
    public async Task The_generated_parameter_keeps_its_name_without_the_prefix()
    {
        var generated = UnitRun.Generated(
            "query by_title(@title: String) { from a in Article where a.title == @title select a }"
        );

        await Assert.That(generated).Contains("ByTitle(string title, global::");
    }

    [Test]
    public async Task A_declaration_without_prefix_states_the_corrected_spelling()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q(title: String) { from a in Article where a.title == @title select a }"
        );

        await Assert
            .That(diagnostics)
            .Contains("ORM060 'title': Parameter 'title' must be written '@title'");
    }

    [Test]
    [Arguments("query q(@title: String) { from a in Article where a.title == title select a }")]
    [Arguments("mutation m(@title: String) { delete Article a where a.title == title }")]
    [Arguments(
        "mutation m(@id: Uuid, @title: String) { update Article a where a.id == @id set { a.title = title } }"
    )]
    public async Task A_use_without_prefix_states_the_corrected_spelling(string unit)
    {
        await Assert
            .That(UnitRun.Diagnostics(unit))
            .IsEquivalentTo(["ORM060 'title': Parameter 'title' must be written '@title'"]);
    }

    [Test]
    [Arguments("query q() { from a in Article where a.title == @ghost select a }")]
    [Arguments("mutation m() { delete Article a where a.title == @ghost }")]
    [Arguments(
        "mutation m(@id: Uuid) { insert Tag t { t.id = @id t.article = @id t.label = @ghost } }"
    )]
    public async Task An_undeclared_parameter_is_named_where_it_is_used(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM012 '@ghost':");
        await Assert.That(diagnostics[0]).Contains("'ghost'");
    }

    [Test]
    public async Task A_with_binding_written_with_prefix_is_refused()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(@id: Uuid, @name: String, @tag: Uuid, @label: String) { with w = (insert Author x { x.id = @id x.name = @name }) insert Tag t { t.id = @tag t.label = @label t.article = @w } }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM012 '@w':");
    }

    [Test]
    public async Task Parameters_keep_the_declared_order()
    {
        var generated = UnitRun.Generated(
            "query q(@b: String, @a: Int) { from a in Article where a.words == @a && a.title == @b select a }"
        );

        await Assert.That(generated).Contains("Q(string b, int a, global::");
    }

    [Test]
    public async Task An_optional_parameter_before_a_required_one_is_refused()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q(@title: optional String, @words: Int) { from a in Article where a.words == @words select a }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM063 '@words':");
    }

    [Test]
    [Arguments("query q(@__x: Int) { from a in Article select a }", "@__x")]
    [Arguments(
        "query q(@cancellationToken: Int) { from a in Article select a }",
        "@cancellationToken"
    )]
    [Arguments("query q(@x: Int, @x: Int) { from a in Article select a }", "@x")]
    [Arguments(
        "mutation m(@w: Uuid, @name: String) { with w = (insert Author x { x.id = @w x.name = @name }) delete Tag t where t.id == @w }",
        "w"
    )]
    public async Task A_name_the_generated_method_cannot_declare_is_refused(string unit, string at)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert
            .That(
                diagnostics.Any(x =>
                    x.StartsWith($"ORM064 '{at}':", System.StringComparison.Ordinal)
                )
            )
            .IsTrue();
    }

    [Test]
    public async Task A_mutation_takes_no_optional_parameter()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(@title: optional String) { delete Article a where a.title == @title }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM062 '@title':");
    }
}
