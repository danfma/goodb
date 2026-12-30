namespace Goodb.SourceGeneration.Tests;

/// <summary>A parameter of a type that is none is held to the rules that do not read its type.</summary>
public sealed class UnknownTypeParameterTests
{
    [Test]
    [Arguments("query q(a: Nope, a: Int) { from x in Article select x }", "ORM130 'a':")]
    [Arguments(
        "mutation m(a: Nope) { with a = (insert Tag t { t.id = t.id }); delete Article x where x.id == a.id }",
        "ORM130 'a':"
    )]
    [Arguments("query q(true: Nope) { from x in Article select x }", "ORM064 'true':")]
    [Arguments(
        "query q(a: optional Nope, b: Int) { from x in Article where x.words == b select x }",
        "ORM063 'b':"
    )]
    [Arguments("mutation m(a: optional Nope) { delete Article x }", "ORM062 'a':")]
    public async Task A_rule_that_reads_no_type_is_told_with_the_unknown_type(
        string unit,
        string told
    )
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert
            .That(diagnostics.Count(x => x.Contains("unknown parameter type")))
            .IsEqualTo(1);

        await Assert
            .That(diagnostics.Count(x => x.StartsWith(told, StringComparison.Ordinal)))
            .IsEqualTo(1);
    }

    [Test]
    [Arguments("query q(a: Nope) { from x in Article where x.title == a select x }")]
    [Arguments("query q(a: List<Nope>) { from x in Article where x.title in a select x }")]
    [Arguments(
        "query q(a: optional Nope) { from x in Article where x.title == a when a select x }"
    )]
    [Arguments("query q(a: Nope) { from x in Article order by x.id take a select x }")]
    [Arguments("query q(title: Nope) { from x in Article where x.title == title select x }")]
    [Arguments("mutation m(a: Nope) { update Article x where x.id == x.id set { x.words = a } }")]
    [Arguments("mutation m(a: Nope) { delete Article x where x.words == a + 1 }")]
    public async Task Nothing_is_said_of_its_uses(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert
            .That(diagnostics.Where(x => !x.StartsWith("ORM072", StringComparison.Ordinal)))
            .Count()
            .IsEqualTo(1);

        await Assert.That(diagnostics[0]).Contains("unknown parameter type");
    }

    [Test]
    public async Task A_repeated_name_is_told_at_the_second_declaration_whose_type_is_unknown()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q(a: Int, a: Nope) { from x in Article select x }"
        );

        // The syntax error that follows it in the unit is left for after, as any that follows a first error is.
        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM130 'a':");
    }
}
