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
