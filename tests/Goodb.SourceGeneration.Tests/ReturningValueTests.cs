using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>returning</c> takes members of the row, and says so of a value with a name (#370).</summary>
public sealed class ReturningValueTests
{
    private const string Update =
        "mutation m(id: Uuid) { update Article a where a.id == id set { a.words = 1 } returning one ";

    [Test]
    [Arguments("{ a.id; n = a.words - 1 }")]
    [Arguments("{ n = a.words; a.id }")]
    [Arguments("n = a.words - 1")]
    [Arguments("{\n a.id\n n = 1\n }")]
    public async Task A_value_with_a_name_is_told_what_returning_takes(string returning)
    {
        var diagnostics = UnitRun.Diagnostics(Update + returning + " }");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM001 'n':");
        await Assert.That(diagnostics[0]).Contains("'returning' takes members of the row");
        await Assert.That(diagnostics[0]).Contains("'{ a.id }'");
        await Assert.That(diagnostics[0]).DoesNotContain("a.n");
    }

    [Test]
    [Arguments("total: Int; number: Int @primary", "{ s.number }")]
    [Arguments(
        "total: Int; shop: Int; number: Int; rules { primary(shop, number) }",
        "{ s.shop; s.number }"
    )]
    [Arguments(
        "total: Int; shop: Author; number: Int; rules { primary(shop, number) }",
        "{ s.number }"
    )]
    [Arguments("total: Int; rank: Int", "{ s.total }")]
    public async Task The_example_is_the_key_of_the_entity(string members, string example)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"entity Sale {{ {members} }} mutation m() {{ update Sale s where s.total == 0 set {{ s.total = 1 }} returning {{ n = 1 }} }}"
        );

        await Assert.That(diagnostics.Single()).Contains($"as '{example}', and no 'n = …'");
    }

    // The value is not read, so the rest of the unit is not either, and no example is known.
    [Test]
    [Arguments("{ a.id; n = a. }")]
    [Arguments("n = count(from b in Article)")]
    public async Task A_value_that_cannot_be_read_is_told_the_same_alone(string returning)
    {
        var diagnostics = UnitRun.Diagnostics(Update + returning + " }");

        await Assert
            .That(diagnostics.Single())
            .Contains("'returning' takes members of the row as they are, and no 'n = …'");
    }

    [Test]
    public async Task A_member_without_its_alias_is_still_told_to_have_it()
    {
        var diagnostics = UnitRun.Diagnostics(Update + "{ a.id; words } }");

        await Assert.That(diagnostics.Single()).Contains("ORM024 'words':");
        await Assert.That(diagnostics.Single()).Contains("write 'a.words'");
    }
}
