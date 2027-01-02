using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Feature 123: <c>session</c> is free as the name of a member, so a name that a unit gives to a row, a value or a record
/// comes before a module, and what follows it is a path as that of any other member.
/// </summary>
public sealed class MemberNamedSessionTests
{
    // A name that means nothing to the language, and that is as long, so that the places of the errors are the same.
    private const string AnyName = "gatheri";

    private const string Schema = """
        module orders

        entity Room { id: Int @primary; number: Int }
        entity Meeting { id: Int @primary; title: String?; room: Room }
        entity Box { id: Int @primary; label: String; note: Int?; session: Meeting }
        entity Slot { session: Date; number: Int; rules { primary(session, number) } }
        entity Visit { id: Int @primary; slot: Slot; year: Int? }

        record NewBox { id: Int; label: String; session: Meeting }

        """;

    [Test]
    [Arguments("mutation m(t: String) { delete Box b where b.session.title == t }")]
    [Arguments("mutation m() { delete Box b where b.session.title is null }")]
    [Arguments("mutation m(n: Int) { delete Box b where b.session.room.number == n }")]
    [Arguments("mutation m(t: String) { delete Box b where !(b.id > 1 && b.session.title == t) }")]
    [Arguments("mutation m(n: Int) { delete Box b where b.session.id == n }")]
    [Arguments(
        "mutation m(t: String) { update Box b where b.session.title == t set { b.label = t } }"
    )]
    [Arguments("mutation m(n: Int) { update Box b where b.id == n set { b.note = b.session.id } }")]
    [Arguments(
        "mutation m(n: Int) { update Box b where b.id == n set { b.note ??= b.session.id + 1 } }"
    )]
    [Arguments(
        "mutation m(t: String, n: Int) { update Box b where b.id == n set { b.note = count(from x in Box where x.session.title == t && x.session.id == b.session.id) } }"
    )]
    [Arguments(
        "mutation m(n: Int) { update Box b where b.id == n set { b.note = 1 } returning { b.session.id } }"
    )]
    [Arguments(
        "mutation m() { delete Meeting m where any(from b in Box where b.session.title == m.title) }"
    )]
    [Arguments(
        "mutation m() { delete Box b where any(from m in Meeting where m.title == b.session.title) }"
    )]
    [Arguments(
        "mutation m(n: Int, s: Meeting) { insert Box b matched by b.id { b.id = n; b.label = \"\"; b.session = s } else update { b.note = b.session.id } }"
    )]
    [Arguments(
        "mutation m(n: Int, s: Meeting) { insert Box b matched by b.id { b.id = n; b.label = \"\"; b.session = s } else update if b.session.id > 3 { b.note = 1 } else keep returning b }"
    )]
    [Arguments(
        "mutation m(boxes: List<NewBox>) { insert Box b from i in boxes { b.id = i.id; b.label = i.label; b.session = i.session; b.note = i.session.id } }"
    )]
    [Arguments("mutation m(i: NewBox) { delete Box b where b.id == i.session.id }")]
    [Arguments(
        "mutation m(d: Date) { with s = (insert Slot x { x.session = d; x.number = 1 }); delete Visit v where v.slot.session == s.session.year }"
    )]
    [Arguments(
        "mutation m(d: Date) { with s = (insert Slot x { x.session = d; x.number = 1 } returning x.session); delete Visit v where v.year == s.session.year }"
    )]
    [Arguments(
        "query q(t: String) { from b in Box where b.session.title == t select { b.session.room.number } }"
    )]
    [Arguments(
        "query q() { from b in Box group b by b.label into g where b.session.title == \"\" select { g.label } }"
    )]
    [Arguments("query q() { from b in Box let c = b where c.session.id == 1 select { b.id } }")]
    public async Task A_unit_reads_it_as_any_other_member(string unit) =>
        await AssertReadAsAnyOther(Schema + unit);

    // So a name, 'session' and another are always a value of the session there.
    [Test]
    [Arguments("rules { check(slot.day.year > 2000) }")]
    [Arguments("rules { unique(number, where: slot.day.year > 2000) }")]
    [Arguments("rules { postgres::policy(slot.day.year > 2000 && number == session.tenant) }")]
    public async Task A_condition_of_the_schema_has_no_path_of_three_names(string rules)
    {
        var (said, _) = Run(
            "module orders\nsession tenant: Int\n"
                + "entity Slot { day: Date; number: Int; rules { primary(day, number) } }\n"
                + $"entity Tour {{ id: Int @primary; number: Int; slot: Slot; {rules} }}"
        );

        await Assert.That(said).Contains("relationship navigation is not allowed");
    }

    [Test]
    public async Task The_body_of_an_extension_reads_it_as_any_other_member() =>
        await AssertReadAsAnyOther(
            Schema
                + "extension Box { title: String? { this.session.title } }\n"
                + "query q() { from b in Box select { b.title } }"
        );

    private static async Task AssertReadAsAnyOther(string text)
    {
        var (said, generated) = Run(text);

        var (saidOfAny, generatedOfAny) = Run(
            text.Replace("session", AnyName, StringComparison.Ordinal)
        );

        await Assert.That(said).IsEqualTo(Renamed(saidOfAny));
        await Assert.That(generated).IsEqualTo(Renamed(generatedOfAny));
    }

    private static string Renamed(string text) =>
        text.Replace(AnyName, "session", StringComparison.Ordinal)
            .Replace("Gatheri", "Session", StringComparison.Ordinal);

    private static (string Said, string Generated) Run(string text)
    {
        var result = GeneratorTestHarness
            .CreateDriver([new TestAdditionalText("schema/app.goql", text)])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        return (
            string.Join(
                "\n",
                result.Diagnostics.Select(x =>
                    $"{x.Id} {x.Location.GetLineSpan().StartLinePosition}: {x.GetMessage(CultureInfo.InvariantCulture)}"
                )
            ),
            string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()))
        );
    }
}
