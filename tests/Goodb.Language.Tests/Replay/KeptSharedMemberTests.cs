using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

/// <summary>
/// A member that a reference shares leaves its entity, which the same file keeps: the reference has to go first, for
/// the rules at the end of a migration do not read a kept entity (040).
/// </summary>
public sealed class KeptSharedMemberTests
{
    private const string AllShared = """
        create module app
        create entity Room { id: Int @primary; number: Int @unique }
        create entity Booking { id: Int @primary; room_number: Int; room: Room by (number shared with room_number) }
        """;

    private const string SharedInPart = """
        create module app
        create entity Tenant { id: Int @primary }
        create entity Room { id: Int @primary; tenant_id: Int; code: String; rules { unique(tenant_id, code) } }
        create entity Booking { id: Int @primary; tenant_id: Int; room: Room by (tenant_id shared, code) }
        """;

    [Test]
    [Arguments(AllShared, "drop room_number")]
    [Arguments(AllShared, "keep room_number")]
    [Arguments(SharedInPart, "drop tenant_id")]
    public async Task A_member_that_a_reference_shares_is_refused_where_it_leaves(
        string school,
        string change
    )
    {
        var said = Replayed.Said(
            school,
            $"module app\nalter entity Booking {{ {change} }}\nkeep entity Booking"
        );

        await Assert.That(said).StartsWith("ORM351 0002(2,24): Reference 'room' cannot take");
        await Assert.That(said).Contains("write 'drop room' before this");
        await Assert.That(said).DoesNotContain("\n");
    }

    // It is there, but cannot hold the part, so the reference would have other columns than it has.
    [Test]
    [Arguments("alter tenant_id: Int?")]
    [Arguments("drop tenant_id; add tenant_id: Int?")]
    public async Task A_member_that_can_no_longer_hold_the_part_is_refused(string change)
    {
        var said = Replayed.Said(
            SharedInPart,
            $"module app\nalter entity Booking {{ {change} }}\nkeep entity Booking"
        );

        await Assert.That(said).StartsWith("ORM351 0002(");
        await Assert.That(said).Contains("is optional");
        await Assert.That(said).Contains("write 'drop room' before this");
    }

    // A kept entity takes the 'drop', and no rules read it until it is live at the end of a migration.
    [Test]
    public async Task A_member_dropped_while_the_entity_was_kept_is_refused_when_it_is_kept_again()
    {
        var said = Replayed.Said(
            AllShared,
            "module app\nkeep entity Booking",
            "module app\nalter entity Booking { drop room_number }",
            "module app\nrestore entity Booking\nkeep entity Booking"
        );

        await Assert.That(said).StartsWith("ORM351 0004(3,13): Reference 'room' cannot take");
        await Assert.That(said).Contains("write 'drop room' before this");
    }

    [Test]
    [Arguments("drop tenant_id")]
    [Arguments("alter tenant_id: Int?")]
    public async Task A_reference_is_not_kept_after_the_member_that_it_shares_left(string change)
    {
        var said = Replayed.Said(
            SharedInPart,
            $"module app\nalter entity Booking {{ {change}; keep room }}"
        );

        await Assert.That(said).StartsWith("ORM351 0002(2,");
        await Assert.That(said).Contains("write 'keep room' before this");
    }

    [Test]
    public async Task A_reference_that_is_kept_first_lets_the_member_go()
    {
        var said = Replayed.Said(
            SharedInPart,
            "module app\nalter entity Booking { keep room; drop tenant_id }"
        );

        await Assert.That(said).IsEmpty();
    }

    [Test]
    [Arguments(AllShared, "drop room; drop room_number")]
    [Arguments(AllShared, "drop room_number; drop room")]
    [Arguments(SharedInPart, "drop room; drop tenant_id")]
    [Arguments(AllShared, "drop room_number; add room_number: Int = 1")]
    public async Task An_entity_whose_references_still_fit_is_kept(string school, string changes)
    {
        var said = Replayed.Said(
            school,
            $"module app\nalter entity Booking {{ {changes} }}\nkeep entity Booking"
        );

        await Assert.That(said).IsEmpty();
    }
}
