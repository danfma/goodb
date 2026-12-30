using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>052: <c>null</c> in a branch of a <c>? :</c> that is the value assigned.</summary>
public sealed class MissingBranchTests
{
    [Test]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool, alias: String) { update Author a where a.id == id set { a.nick = keep ? alias : null } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool) { update Author a where a.id == id set { a.nick = keep ? null : \"x\" } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool, alias: String) { update Author a where a.id == id set { a.nick = (keep ? alias : null) } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool, other: Bool, alias: String) { update Author a where a.id == id "
            + "set { a.nick = keep ? (other ? alias : null) : null } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool, other: Bool, alias: String) { update Author a where a.id == id "
            + "set { a.nick = keep ? null : other ? null : alias } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool, alias: String) { insert Author a { a.id = id; a.name = \"x\"; a.nick = keep ? alias : null } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool, alias: String) { insert Author a matched by a.id { a.id = id; a.name = \"x\" } "
            + "else update { a.nick = keep ? alias : null } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool, writer: Uuid) { update Article a where a.id == id set { a.editor.id = keep ? writer : null } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool, score: Int) { update Article a where a.id == id set { a.rating = keep ? score : null } }"
    )]
    public async Task A_branch_of_an_assigned_value_may_be_null(string unit)
    {
        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
    }

    [Test]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool, name: String) { update Author a where a.id == id set { a.name = keep ? name : null } }",
        "name"
    )]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool, writer: Uuid) { update Article a where a.id == id set { a.writer.id = keep ? null : writer } }",
        "writer"
    )]
    public async Task A_required_member_takes_no_null_branch(string unit, string member)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM065 ");
        await Assert
            .That(diagnostics[0])
            .Contains($"'{member}' is required, and 'null' is a missing value");
    }

    // The other branch is held to the list of the member (ORM425), as any value written to it is.
    [Test]
    [Arguments("keep ? \"lost\" : null")]
    [Arguments("keep ? null : (keep ? \"lost\" : null)")]
    public async Task A_value_beside_a_null_branch_has_to_be_listed(string value)
    {
        var diagnostics = UnitRun.DiagnosticIds(
            "entity Parcel { id: Int @primary; state: String? @one_of(\"sent\", \"held\") }\n"
                + $"mutation m(id: Int, keep: Bool) {{ update Parcel p where p.id == id set {{ p.state = {value} }} }}"
        );

        await Assert.That(diagnostics).IsEquivalentTo(["ORM425"]);
    }

    [Test]
    [Arguments("a.nick = keep ? null : null", "both values")]
    [Arguments("a.nick = keep ? null : (keep ? null : null)", "both values")]
    public async Task Two_null_branches_are_refused(string assignment, string expected)
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid, keep: Bool) { update Author a where a.id == id set { "
                + assignment
                + " } }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains(expected);
    }

    [Test]
    [Arguments("query q(keep: Bool) { from a in Author select { n = keep ? a.name : null } }")]
    [Arguments(
        "query q(keep: Bool) { from a in Author where a.name == (keep ? \"x\" : null) select a }"
    )]
    [Arguments(
        "query q(keep: Bool) { from a in Author where keep ? null : a.id == a.id select a }"
    )]
    [Arguments("query q(keep: Bool) { from a in Author let n = keep ? a.name : null; select a }")]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool) { update Author a where a.id == id set { a.nick = (keep ? a.name : null) ?? \"x\" } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool) { update Author a where a.id == id set { a.nick = (keep ? a.name : null) + \"x\" } }"
    )]
    [Arguments(
        "mutation m(id: Uuid, keep: Bool) { delete Author a where a.nick == (keep ? \"x\" : null) }"
    )]
    public async Task Elsewhere_it_is_refused_and_told_where_it_can_be(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains("'null'");
        await Assert.That(diagnostics[0]).Contains("'? :'");
    }

    [Test]
    public async Task A_compound_assignment_takes_no_null_branch()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(id: Uuid, keep: Bool) { update Article a where a.id == id set { a.rating += keep ? 1 : null } }"
        );

        await Assert.That(diagnostics[0]).Contains("only assigned with '='");
    }
}
