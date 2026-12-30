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
        module app

        entity User { id: Long @primary }
        entity Badge { id: Long @primary; owner: User; holder: User? }
        entity Stamp { id: Long @primary; badge: Badge }

        entity Seat { user: User; number: Int; rules { primary(user, number) } }
        entity Ticket { id: Long @primary; seat: Seat }
        entity Visit { id: Long @primary; visitor: User; seat: Seat by (user shared with visitor, number) }
        """;

    [Test]
    [Arguments("query q(owner: User) { from b in Badge where; b.owner == owner select b }")]
    [Arguments("query q(owner: User) { from b in Badge where owner != b.owner select b }")]
    [Arguments(
        "query q(owner: optional User) { from b in Badge where; b.holder == owner when owner select b }"
    )]
    [Arguments("query q(owner: User) { from s in Stamp where; s.badge.owner == owner select s }")]
    [Arguments("query q() { from b in Badge where; b.owner == b.holder select b }")]
    [Arguments("mutation m(owner: User) { delete Badge b where; b.owner == owner }")]
    [Arguments(
        "mutation m(id: Long) { atomic { with user = (insert User x { x.id = id }); delete Badge b where b.owner == user } }"
    )]
    [Arguments(
        "mutation m(id: Long) { atomic { with user = (delete Badge x where; x.id == id returning x.id); delete Badge b where; b.owner.id == user } }"
    )]
    [Arguments(
        "mutation m(id: Long) { atomic { with user = (delete Badge x where; x.id == id returning x.id); delete Badge b where b.owner.id != user } }"
    )]
    public async Task A_key_is_compared_with_the_reference(string unit)
    {
        await Assert.That(Diagnostics(unit)).IsEmpty();
    }

    // Plain values, literals, membership and ordering are refused on a reference key (086).
    [Test]
    [Arguments("query q() { from b in Badge where; b.owner == 1 select b }", "ORM634")]
    [Arguments("query q(owner: User) { from b in Badge where b.owner < owner select b }", "ORM342")]
    [Arguments(
        "query q(owner: String) { from b in Badge where; b.owner == owner select b }",
        "ORM634"
    )]
    [Arguments(
        "query q(owners: List<Long>) { from b in Badge where b.owner in owners select b }",
        "ORM634"
    )]
    [Arguments(
        "mutation m(id: Long) { with count = (delete Badge x where x.id == id); delete Badge b where b.owner == count }",
        "ORM634"
    )]
    public async Task Anything_else_is_refused(string unit, string expectedId)
    {
        await Assert.That(Diagnostics(unit)).Contains(expectedId);
    }

    // A value that may be missing is compared with nothing (052), whatever has the key.
    [Test]
    [Arguments("query q(owner: #type?) { from b in Badge where b.owner#part == owner select b }")]
    [Arguments("query q(owner: #type?) { from b in Badge where owner != b.owner#part select b }")]
    [Arguments("query q(owner: #type?) { from b in Badge where b.holder#part == owner select b }")]
    public async Task A_value_that_may_be_missing_is_told_as_beside_the_key(string unit)
    {
        var whole = Diagnostics(
            unit.Replace("#type", "User", System.StringComparison.Ordinal)
                .Replace("#part", string.Empty, System.StringComparison.Ordinal)
        );

        var member = Diagnostics(
            unit.Replace("#type", "Long", System.StringComparison.Ordinal)
                .Replace("#part", ".id", System.StringComparison.Ordinal)
        );

        await Assert.That(whole).IsNotEmpty();
        await Assert.That(whole).IsEquivalentTo(member);
    }

    [Test]
    [Arguments("query q(owner: User) { from b in Badge where b?.owner == owner select b }")]
    [Arguments("query q(owner: User) { from b in Badge where owner == b?.owner select b }")]
    public async Task A_conditional_access_that_does_not_belong_is_told_once(string unit)
    {
        await Assert.That(Diagnostics(unit).Length).IsEqualTo(1);
    }

    // The row holds the column of a part of its composite reference, without joining the target table.
    [Test]
    [Arguments("query q(user: #type) { from t in Ticket where #seat == user select t }")]
    [Arguments("mutation m(user: #type) { delete Ticket t where #seat == user }")]
    [Arguments(
        "mutation m(user: #type, id: Long) { update Ticket t where #seat == user set { t.id = id } }"
    )]
    public async Task A_part_of_a_composite_reference_is_read_without_a_join(string unit)
    {
        var whole = Source(
            unit.Replace("#type", "User", System.StringComparison.Ordinal)
                .Replace("#seat", "t.seat.user", System.StringComparison.Ordinal)
        );

        var named = Source(
            unit.Replace("#type", "Long", System.StringComparison.Ordinal)
                .Replace("#seat", "t.seat.user.id", System.StringComparison.Ordinal)
        );

        await Assert.That(whole).Contains("\"seat_user_id\" = $").And.DoesNotContain("JOIN");
        await Assert.That(named).Contains("\"seat_user_id\" = $").And.DoesNotContain("JOIN");
    }

    [Test]
    public async Task A_part_that_shares_its_column_is_read_from_that_column()
    {
        var source = Source(
            "query q(user: User) { from v in Visit where; v.seat.user == user select v }"
        );

        await Assert.That(source).Contains("\"visitor_id\" = $1");
        await Assert.That(source).DoesNotContain("JOIN");
    }

    [Test]
    public async Task The_foreign_key_of_the_row_is_read_without_a_join()
    {
        var source = Source(
            "query q(owner: User) { from b in Badge where; b.owner == owner select b }"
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
