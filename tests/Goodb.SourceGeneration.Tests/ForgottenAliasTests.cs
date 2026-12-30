using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Without the prefix of a parameter, a forgotten alias would compare the parameter with itself and keep every row,
/// so no such unit is built: there is no statement for either database.
/// </summary>
public sealed class ForgottenAliasTests
{
    [Test]
    [Arguments("query q(id: Uuid) { from a in Article where id == id select a }")]
    [Arguments("mutation m(id: Uuid) { delete Article a where id == id }")]
    [Arguments("mutation m(id: Uuid) { update Article a where id == id set { a.words = 1 } }")]
    [Arguments(
        "mutation m(id: Uuid, other: Uuid) { with d = (delete Article a where id == id); delete Tag t where t.id == other }"
    )]
    [Arguments("query q(id: optional Uuid) { from a in Article where id == id when id select a }")]
    [Arguments("mutation m(id: Uuid) { delete Article a where !(id != id) }")]
    [Arguments("mutation m(id: Uuid) { delete Article a where a.words == 1 || id == id }")]
    [Arguments("mutation m(id: Uuid) { delete Article a where a.id == id && (id) >= id }")]
    [Arguments("mutation m(id: Uuid) { delete Article a where a.id == a.id }")]
    [Arguments("query q() { from a in Article where a.words + 1 < (a.words + 1) select a }")]
    [Arguments("query q() { from a in Article where 1 == 1 || a.done select a }")]
    [Arguments("query q() { from a in Article order by a.id select { x = a.words != a.words } }")]
    [Arguments("query q() { from a in Article order by a.words > a.words ? 1 : 2 select a }")]
    [Arguments(
        "mutation m(id: Uuid) { update Article a where a.id == id set { a.done = a.done == a.done } }"
    )]
    [Arguments(
        "mutation m(title: String) { delete Article a where a.done || title.Contains(title) }"
    )]
    public async Task A_value_compared_with_itself_is_refused(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM070 ");
        var generated = UnitRun.Generated(unit);

        await Assert.That(generated).DoesNotContain("static partial class AppQueries");
        await Assert.That(generated).DoesNotContain("static partial class AppCommands");
    }

    [Test]
    public async Task A_parameter_compared_with_itself_suggests_the_member()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid) { delete Article a where id == id }"
        );

        await Assert.That(diagnostics[0]).Contains("'a.id == id'");
    }

    [Test]
    [Arguments(
        "query q(id: Uuid, other: Uuid) { from a in Article where id == other select a }",
        "'a.id == other'"
    )]
    [Arguments("mutation m(words: Int) { delete Article a where words == 1 }", "'a.words == 1'")]
    [Arguments(
        "mutation m(ids: List<Uuid>, id: List<Uuid>) { delete Article a where a.done && ids == ids }",
        null
    )]
    [Arguments(
        "mutation m(id: Uuid, ids: List<Uuid>) { delete Article a where id in ids }",
        "'a.id in ids'"
    )]
    [Arguments(
        "mutation m(id: Uuid, ids: List<Uuid>) { delete Article a where id not in ids }",
        "'a.id not in ids'"
    )]
    [Arguments("mutation m(done: Bool) { delete Article a where !done == false }", null)]
    public async Task A_condition_without_a_member_is_refused(string unit, string? suggestion)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        var generated = UnitRun.Generated(unit);

        await Assert.That(generated).DoesNotContain("static partial class AppQueries");
        await Assert.That(generated).DoesNotContain("static partial class AppCommands");

        if (suggestion is not null)
        {
            await Assert.That(diagnostics[0]).StartsWith("ORM071 ");
            await Assert.That(diagnostics[0]).Contains(suggestion);
        }
    }

    [Test]
    [Arguments("query q(flag: Bool) { from a in Article where flag select a }")]
    [Arguments("query q(n: Int) { from a in Article where a.done where n > 0 select a }")]
    [Arguments("query q(n: Int) { from a in Article where a.done && (n > 0 || n < -1) select a }")]
    [Arguments("mutation m(n: Int) { delete Article a where !(n > 0) }")]
    [Arguments("mutation m() { delete Article a where false }")]
    [Arguments(
        "mutation m(id: Uuid, words: Int) { delete Article a where a.id == id && (words in [1]) }"
    )]
    [Arguments("query q(n: optional Int) { from a in Article where n > 0 when n select a }")]
    [Arguments(
        "mutation m(id: Uuid) { with d = (delete Tag t where t.id == id); delete Article a where d > 0 }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { with d = (delete Tag t where id != id); delete Article a where a.id == id }"
    )]
    public async Task Each_condition_joined_by_and_reads_a_member(string unit)
    {
        var diagnostics = UnitRun.DiagnosticIds(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert
            .That(diagnostics[0])
            .IsEqualTo(unit.Contains("id != id") ? "ORM070" : "ORM071");
        var generated = UnitRun.Generated(unit);

        await Assert.That(generated).DoesNotContain("static partial class AppQueries");
        await Assert.That(generated).DoesNotContain("static partial class AppCommands");
    }

    [Test]
    [Arguments(
        "query q(all: Bool, owner: String) { from a in Article where all || a.title == owner select a }"
    )]
    [Arguments(
        "mutation m(all: Bool, ids: List<Uuid>) { delete Article a where all || a.id in ids }"
    )]
    [Arguments(
        "mutation m(n: Int) { delete Article a where !(n > a.words) && a.writer.name == \"x\" }"
    )]
    [Arguments(
        "mutation m(id: Uuid) { atomic { with d = (delete Tag t where t.id == id); delete Article a where a.id == id && a.words > d } }"
    )]
    public async Task A_parameter_may_widen_a_condition_that_reads_a_member(string unit)
    {
        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
    }

    [Test]
    public async Task A_check_of_the_schema_is_not_affected()
    {
        var diagnostics = UnitRun.SchemaDiagnostics(
            "entity Same { id: Int @primary; low: Int @check(low == low && 1 == 1) }"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("a.words = words + 1")]
    [Arguments("a.words = words ?? 0")]
    [Arguments("a.words = a.order > 0 ? words : 0")]
    [Arguments("a.words = -words")]
    [Arguments("a.words = a.order + (words)")]
    public async Task A_calculation_that_would_take_the_parameter_for_the_member_is_refused(
        string assignment
    )
    {
        var diagnostics = UnitRun.Diagnostics(
            $"mutation m(id: Uuid, words: Int) {{ update Article a where a.id == id set {{ {assignment} }} }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM072 'words':");
        await Assert
            .That(diagnostics[0])
            .Contains("write 'a.words' for the member, or give the parameter another name");
    }

    [Test]
    public async Task A_method_of_a_parameter_named_as_the_member_is_refused()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid, title: String) { update Article a where a.id == id set { a.title = title.Trim() } }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM072 'title':");
    }

    [Test]
    public async Task A_binding_named_as_the_member_is_refused_in_a_calculation()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid) { with words = (delete Tag t where t.id == id); update Article a where a.id == id set { a.words = words + 1 } }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains("give the binding another name");
    }

    [Test]
    public async Task An_insert_only_asks_for_another_name()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(key: Uuid, label: String) { insert Tag t { t.id = key; t.article.id = key; t.label = label + \"!\" } }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM072 'label':");
        await Assert.That(diagnostics[0]).Contains("give the parameter another name");
        await Assert.That(diagnostics[0]).DoesNotContain("t.label'");
    }

    [Test]
    [Arguments("a.words = words")]
    [Arguments("a.words = (words)")]
    [Arguments("a.words = a.words + words")]
    [Arguments("a.words += words")]
    [Arguments("a.words += words * 2")]
    [Arguments("a.words -= words")]
    [Arguments("a.order = words + 1")]
    public async Task A_value_that_cannot_be_taken_for_the_member_stays_valid(string assignment)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"mutation m(id: Uuid, words: Int) {{ update Article a where a.id == id set {{ {assignment} }} }}"
        );

        await Assert.That(diagnostics).IsEmpty();
    }
}
