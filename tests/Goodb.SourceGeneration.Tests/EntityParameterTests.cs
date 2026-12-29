using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The name of an entity as the type of a parameter (040): why it is none is told by what the name is, and never as if
/// nothing had it.
/// </summary>
public sealed class EntityParameterTests
{
    private const string A = """
        module a;
        entity Venue { row: Int; number: Int; rules { primary(row, number); } }
        entity Visit { id: Long @primary; }
        """;

    private const string B = "module b; entity Venue { x: Int; y: Int; rules { primary(x, y); } }";

    [Test]
    [Arguments("query by_param(venue: Venue) { from v in a.Venue where v.row == 1 select v }")]
    [Arguments("query by_param(venue: optional Venue) { from v in a.Venue select v }")]
    [Arguments("mutation m(venue: Venue) { delete a.Visit v where v.id == 1 }")]
    public async Task A_name_of_two_other_modules_says_to_write_the_module(string unit)
    {
        var told = Told(A, B, "module c; " + unit);

        await Assert
            .That(told)
            .IsEquivalentTo([
                "ORM043 'venue' targets the entity 'Venue', which is declared in more than one module (a, b); "
                    + "write the module in front of it, as 'a.Venue'",
            ]);
    }

    [Test]
    public async Task The_module_in_front_of_the_name_is_the_way_out()
    {
        const string unit = "query q(venue: a.Venue) { from v in a.Venue select v }";

        await Assert.That(Told(A, B, "module c; " + unit)).IsEmpty();
        await Assert
            .That(Told(A, B + " query q(venue: Venue) { from v in Venue select v }"))
            .IsEmpty();
    }

    [Test]
    [Arguments("entity Visit { id: Int @primary; }", "'Int'")]
    [Arguments("entity Visit { id: Uuid @primary; }", "'Uuid'")]
    [Arguments("alias Number = Long; entity Visit { id: Number @primary; }", "'Number'")]
    [Arguments(
        "scalar Number extending Long @csharp(\"Domain.Number\", converter: \"Domain.Conversion\"); entity Visit { id: Number @primary; }",
        "'Number'"
    )]
    public async Task An_entity_with_a_key_of_one_member_names_the_type_of_its_key(
        string entity,
        string type
    )
    {
        var told = Told($"module a; {entity} query q(visit: Visit) {{ from v in Visit select v }}");

        await Assert.That(string.Join('\n', told.Skip(1))).IsEmpty();
        await Assert.That(told[0]).StartsWith("ORM553 Parameter 'visit'");
        await Assert
            .That(told[0])
            .Contains("composite key")
            .And.Contains("write its type, " + type);
    }

    // The type that is told is taken.
    [Test]
    public async Task The_type_that_is_told_is_the_way_out()
    {
        const string unit =
            "module c; query q(visit: Long) { from v in a.Visit where v.id == visit select v }";

        await Assert.That(Told(A, unit)).IsEmpty();
    }

    [Test]
    public async Task An_entity_without_a_key_says_so()
    {
        var told = Told(
            "module a; entity Log { text: String; } query q(log: Log) { from l in Log select l }"
        );

        await Assert.That(told.Count).IsEqualTo(1);
        await Assert.That(told[0]).StartsWith("ORM553").And.Contains("'Log' has no key");
    }

    [Test]
    [Arguments("Nope")]
    [Arguments("nowhere.Venue")]
    public async Task A_name_that_nothing_has_is_unknown(string type)
    {
        var told = Told(A, $"module c; query q(p: {type}) {{ from v in a.Venue select v }}");

        await Assert.That(told.Count).IsGreaterThanOrEqualTo(1);
        await Assert.That(told[0]).StartsWith("ORM001").And.Contains("unknown parameter type");
    }

    [Test]
    [Arguments("query q(xs: List<Visit>) { from v in Visit select v }", "'Visit';")]
    [Arguments("query q(xs: List<Venue>) { from v in Venue select v }", "'Venue';")]
    [Arguments("mutation m(xs: List<Visit>) { delete Visit v where v.id == 1 }", "'Visit';")]
    [Arguments("query q(xs: List<Visit>?) { from v in Visit select v }", "'Visit';")]
    [Arguments(
        "alias V = Visit; query q(xs: List<V>) { from v in Visit select v }",
        "'Visit', written 'V';"
    )]
    [Arguments(
        "alias Vs = List<Visit>; query q(xs: Vs) { from v in Visit select v }",
        "'Visit', written 'Vs';"
    )]
    public async Task A_list_parameter_of_an_entity_says_it_is_an_entity_and_what_may_stand_there(
        string unit,
        string named
    )
    {
        var told = Told(A + "\n" + unit);

        await Assert.That(told.Count).IsEqualTo(1);

        await Assert
            .That(told[0])
            .StartsWith("ORM555 Parameter 'xs'")
            .And.Contains($"list of the entity {named}")
            .And.Contains("value types and scalars, or records in a mutation");
    }

    [Test]
    [Arguments("query q(xs: List<a.Visit>) { from v in a.Visit select v }", "a.Visit")]
    [Arguments("query q(xs: List<Venue>) { from v in a.Venue select v }", "Venue")]
    public async Task A_list_parameter_of_an_entity_from_another_module_is_refused_as_an_entity(
        string unit,
        string entity
    )
    {
        var told = Told(A, B, "module c; " + unit);

        await Assert.That(told.Count).IsEqualTo(1);

        await Assert
            .That(told[0])
            .StartsWith("ORM555 Parameter 'xs'")
            .And.Contains($"list of the entity '{entity}'");
    }

    [Test]
    [Arguments("Nope")]
    [Arguments("nowhere.Venue")]
    public async Task A_list_parameter_of_an_unknown_name_stays_unknown(string type)
    {
        var told = Told(A, $"module c; query q(xs: List<{type}>) {{ from v in a.Venue select v }}");

        await Assert.That(told.Count).IsGreaterThanOrEqualTo(1);
        await Assert.That(told[0]).StartsWith("ORM001").And.Contains("unknown parameter type");
    }

    private static IReadOnlyList<string> Told(params string[] files) =>
        [
            .. GeneratorTestHarness
                .CreateDriver([
                    .. files.Select((x, i) => new TestAdditionalText($"schema/f{i}.goql", x)),
                ])
                .RunGenerators(Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Entities"))
                .GetRunResult()
                .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error || x.Id == "CS8785")
                .Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}"),
        ];
}
