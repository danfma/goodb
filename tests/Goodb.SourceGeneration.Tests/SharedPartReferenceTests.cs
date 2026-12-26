using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A reference that shares members of its owner, as <c>Student(tenant_id: tenant_id)</c> (040): what is accepted, and
/// what is a build error.
/// </summary>
public sealed class SharedPartReferenceTests
{
    private const string Targets =
        "@primary(tenant_id, id) entity Pair { tenant_id: Int; id: Int; name: String; }\n"
        + "@unique(tenant_id, id) entity Single { id: Int @primary; tenant_id: Int; other: Int; }\n"
        + "entity Tenant { id: Int @primary; }\n"
        + "@unique(owner, id) entity Owned { id: Int @primary; owner: Tenant; }\n";

    [Test]
    [Arguments("tenant_id: Int; p: Pair(tenant_id: tenant_id);")]
    [Arguments("school: Int; p: Pair(tenant_id: school);")]
    [Arguments("tenant_id: Int; p: Pair(tenant_id: tenant_id)?;")]
    [Arguments("tenant_id: Int; s: Single(tenant_id: tenant_id);")]
    [Arguments("tenant_id: Int; a: Pair(tenant_id: tenant_id); b: Single(tenant_id: tenant_id)?;")]
    [Arguments("owner: Tenant; o: Owned(owner: owner);")]
    [Arguments("tenant_id: Int; s: Single(tenant_id: tenant_id) @column(\"its_single\");")]
    public async Task A_shared_part_is_accepted(string members)
    {
        var result = Run($"{Targets}entity U {{ id: Int @primary; {members} }}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_part_is_held_by_a_member_of_a_trait_or_of_an_abstract_entity()
    {
        var result = Run(
            Targets
                + "trait Tenanted { tenant_id: Int; }\n"
                + "abstract entity Row { p: Pair(tenant_id: tenant_id); }\n"
                + "entity U extending Row, Tenanted { id: Int @primary; }"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("tenant_id: Int; p: Pair(nothing: tenant_id);", "ORM350")]
    [Arguments("tenant_id: Int; p: Pair(tenant_id: nothing);", "ORM351")]
    [Arguments("tenant_id: Long; p: Pair(tenant_id: tenant_id);", "ORM351")]
    [Arguments("tenant_id: Int?; p: Pair(tenant_id: tenant_id);", "ORM351")]
    [Arguments("tenant_id: Int @concurrency; p: Pair(tenant_id: tenant_id);", "ORM351")]
    [Arguments("tenant_id: Tenant; p: Pair(tenant_id: tenant_id);", "ORM351")]
    [Arguments("p: Pair(tenant_id: p);", "ORM351")]
    [Arguments("owner: Int; o: Owned(owner: owner);", "ORM351")]
    [Arguments("tenant_id: Int; s: Single(other: tenant_id);", "ORM352")]
    [Arguments(
        "tenant_id: Int; other: Int; s: Single(tenant_id: tenant_id, other: other);",
        "ORM352"
    )]
    [Arguments("tenant_id: Int; n: Int; p: Pair(tenant_id: tenant_id, id: n);", "ORM353")]
    [Arguments("tenant_id: Int; n: Int; s: Single(id: n);", "ORM353")]
    [Arguments("tenant_id: Int; p: Pair(tenant_id: tenant_id, tenant_id: tenant_id);", "ORM354")]
    [Arguments("tenant_id: Int; p: Pair();", "ORM354")]
    [Arguments("tenant_id: Int; p: Pair(tenant_id: [tenant_id]);", "ORM354")]
    [Arguments("tenant_id: Int; p: Pair?(tenant_id: tenant_id);", "ORM354")]
    public async Task A_shared_part_that_cannot_be_held_is_a_build_error(
        string members,
        string code
    )
    {
        var result = Run($"{Targets}entity U {{ id: Int @primary; {members} }}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo([code]);
    }

    [Test]
    public async Task The_unique_to_add_is_written()
    {
        var result = Run($"{Targets}entity U {{ id: Int @primary; o: Int; s: Single(other: o); }}");

        var message = result
            .Diagnostics[0]
            .GetMessage(System.Globalization.CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("@unique(other, id)");
    }

    [Test]
    public async Task Two_references_that_hold_each_other_are_refused()
    {
        var result = Run(
            "@primary(t, id) entity A { t: Int; id: Int; }\n"
                + "@primary(t, id) entity B { t: Int; id: Int; }\n"
                + "@unique(a, id) entity C { id: Int @primary; a: A; }\n"
                + "entity U { id: Int @primary; x: C(a: y); y: C(a: x); }"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM351");
    }

    [Test]
    [Arguments("query q(p: Pair) { from u in U where u.p == p select u }")]
    [Arguments("query q() { from u in U where u.p is null || u.p != u.q select u }")]
    [Arguments(
        "query q(n: Int) { from u in U where u.p.tenant_id == n || u.s.tenant_id == n select u }"
    )]
    [Arguments("query q() { from u in U where u.s == u.t select u }")]
    [Arguments("query q() { from u in U order by u.p, u.s select u }")]
    [Arguments(
        "mutation m(p: Pair, s: Int) { insert U u { u.id = 1, u.tenant_id = 2, u.p = p, u.s = s } returning u }"
    )]
    [Arguments("mutation m() { update U u where u.id == 1 set { u.q = u.p, u.t = u.s } }")]
    public async Task A_unit_over_a_shared_reference_is_accepted(string unit)
    {
        var result = Run(Referring + unit);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("query q(n: Int) { from u in U where u.s == n select u }")]
    [Arguments("query q() { from u in U select { x = u.p } }")]
    [Arguments("query q(s: Int) { from u in U where u.p == u.s select u }")]
    public async Task A_shared_reference_where_one_value_is_expected_is_a_build_error(string unit)
    {
        var result = Run(Referring + unit);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task An_insert_that_leaves_the_shared_member_out_is_refused_as_for_any_required_member()
    {
        var result = Run(
            Referring + "mutation m(p: Pair, s: Int) { insert U u { u.id = 1, u.p = p, u.s = s } }"
        );

        var messages = result.Diagnostics.Select(x =>
            x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
        );

        await Assert.That(string.Join(" ", messages)).Contains("tenant_id");
    }

    [Test]
    public async Task The_shared_member_has_no_second_property_and_the_reference_keeps_its_own()
    {
        var result = Run(Referring);

        var entity = result
            .Results[0]
            .GeneratedSources.Single(x =>
                x.HintName.EndsWith("App.U.g.cs", StringComparison.Ordinal)
            )
            .SourceText.ToString();

        await Assert.That(entity).Contains("PId");
        await Assert.That(entity).Contains("SId");
        await Assert.That(entity).DoesNotContain("PTenantId");
        await Assert.That(entity).DoesNotContain("STenantId");
    }

    private const string Referring =
        Targets
        + "entity U { id: Int @primary; tenant_id: Int; p: Pair(tenant_id: tenant_id); "
        + "q: Pair(tenant_id: tenant_id)?; s: Single(tenant_id: tenant_id); "
        + "t: Single(tenant_id: tenant_id)?; }\n";

    private static GeneratorDriverRunResult Run(string declarations) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app;\n" + declarations))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
