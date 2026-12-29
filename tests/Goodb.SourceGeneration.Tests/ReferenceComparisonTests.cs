using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A reference to an entity with a key of one member is compared with a value of that key (045).</summary>
public sealed class ReferenceComparisonTests
{
    private const string Schema = """
        module app;

        entity User { id: Long @primary; }
        entity Badge { id: Long @primary; owner: User; holder: User?; }
        entity Stamp { id: Long @primary; badge: Badge; }

        entity Seat { user: User; number: Int; rules { primary(user, number); } }
        entity Ticket { id: Long @primary; seat: Seat; }
        entity Visit { id: Long @primary; visitor: User; seat: Seat by (user shared with visitor, number); }
        """;

    [Test]
    [Arguments("query q(owner: Long) { from b in Badge where b.owner == owner select b }")]
    [Arguments("query q(owner: Long) { from b in Badge where owner != b.owner select b }")]
    [Arguments(
        "query q(owner: optional Long) { from b in Badge where b.holder == owner when owner select b }"
    )]
    [Arguments("query q(owner: Long) { from s in Stamp where s.badge.owner == owner select s }")]
    [Arguments("mutation m(owner: Long) { delete Badge b where b.owner == owner }")]
    [Arguments(
        "mutation m(id: Long) { atomic { with user = (delete Badge x where x.id == id returning x.id) delete Badge b where b.owner == user } }"
    )]
    [Arguments(
        "mutation m(id: Long) { atomic { with user = (delete Badge x where x.id == id returning x.id) delete Badge b where b.owner != user } }"
    )]
    public async Task A_value_of_the_key_is_compared_with_the_reference(string unit)
    {
        await Assert.That(Diagnostics(unit)).IsEmpty();
    }

    // Two rows compare the members that they mean, and a written value says which member it is of.
    [Test]
    [Arguments("query q() { from b in Badge where b.owner == b.holder select b }")]
    [Arguments("query q() { from b in Badge where b.owner == 1 select b }")]
    [Arguments("query q(owner: Long) { from b in Badge where b.owner < owner select b }")]
    [Arguments("query q(owner: String) { from b in Badge where b.owner == owner select b }")]
    [Arguments("query q(owners: List<Long>) { from b in Badge where b.owner in owners select b }")]
    [Arguments(
        "mutation m(id: Long) { with count = (delete Badge x where x.id == id) delete Badge b where b.owner == count }"
    )]
    public async Task Anything_else_still_asks_for_a_member(string unit)
    {
        await Assert.That(Diagnostics(unit)).Contains("ORM065");
    }

    // A value that may be missing is compared with nothing (052), whatever has the key.
    [Test]
    [Arguments("query q(owner: Long?) { from b in Badge where b.owner == #owner select b }")]
    [Arguments("query q(owner: Long?) { from b in Badge where owner != b.#owner select b }")]
    [Arguments("query q(owner: Long?) { from b in Badge where b.#holder == owner select b }")]
    public async Task A_value_that_may_be_missing_is_told_as_beside_the_key(string unit)
    {
        var whole = Diagnostics(unit.Replace("#", string.Empty, System.StringComparison.Ordinal));

        var member = Diagnostics(
            unit.Replace("#owner == owner", "owner.id == owner", System.StringComparison.Ordinal)
                .Replace(
                    "b.owner == #owner",
                    "b.owner.id == owner",
                    System.StringComparison.Ordinal
                )
                .Replace("b.#owner", "b.owner.id", System.StringComparison.Ordinal)
                .Replace("b.#holder", "b.holder.id", System.StringComparison.Ordinal)
        );

        await Assert.That(whole).IsNotEmpty();
        await Assert.That(whole).IsEquivalentTo(member);
    }

    [Test]
    [Arguments("query q(owner: Long) { from b in Badge where b?.owner == owner select b }")]
    [Arguments("query q(owner: Long) { from b in Badge where owner == b?.owner select b }")]
    public async Task A_conditional_access_that_does_not_belong_is_told_once(string unit)
    {
        await Assert.That(Diagnostics(unit).Length).IsEqualTo(1);
    }

    // The row holds the column of a part of its composite reference, as when the key of the part is named.
    [Test]
    [Arguments("query q(user: Long) { from t in Ticket where #seat == user select t }")]
    [Arguments("mutation m(user: Long) { delete Ticket t where #seat == user }")]
    [Arguments(
        "mutation m(user: Long, id: Long) { update Ticket t where #seat == user set { t.id = id } }"
    )]
    public async Task A_part_of_a_composite_reference_is_read_without_a_join(string unit)
    {
        var whole = Source(unit.Replace("#seat", "t.seat.user", System.StringComparison.Ordinal));

        var named = Source(
            unit.Replace("#seat", "t.seat.user.id", System.StringComparison.Ordinal)
        );

        await Assert.That(whole).IsEqualTo(named);
        await Assert.That(whole).DoesNotContain("JOIN");
    }

    [Test]
    public async Task A_part_that_shares_its_column_is_read_from_that_column()
    {
        var source = Source(
            "query q(user: Long) { from v in Visit where v.seat.user == user select v }"
        );

        await Assert.That(source).Contains("\"visitor_id\" = $1");
        await Assert.That(source).DoesNotContain("JOIN");
    }

    [Test]
    public async Task The_foreign_key_of_the_row_is_read_without_a_join()
    {
        var source = Source(
            "query q(owner: Long) { from b in Badge where b.owner == owner select b }"
        );

        await Assert.That(source).Contains("\"owner_id\" = $1");
        await Assert.That(source).DoesNotContain("JOIN");
    }

    // Without the snapshot of the schema, which holds the text of the unit.
    private static string Source(string unit) =>
        string.Join(
            '\n',
            Run(unit)
                .GeneratedTrees.Select(x => x.ToString())
                .Where(x => !x.Contains("SchemaSource"))
        );

    private static GeneratorDriverRunResult Run(string unit) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + "\n" + unit))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

    private static string[] Diagnostics(string unit) =>
        [.. Run(unit).Diagnostics.Select(x => x.Id)];
}
