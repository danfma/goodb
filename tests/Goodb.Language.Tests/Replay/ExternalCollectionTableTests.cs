using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// Features 048 and 049: nothing is created for an external entity, so it has no collection with a table of its own.
public sealed class ExternalCollectionTableTests
{
    [Test]
    public async Task A_migration_gives_an_external_entity_no_collection_with_a_table()
    {
        var said = Replayed.Said(
            "create module shop; external entity Customer { id: Int @primary; tags: Set<String>(table: \"t\"); }"
        );

        await Assert.That(said).Contains("is external, for which nothing is created");
    }

    // Feature 069: by whichever of the two the other is joined.
    [Test]
    [Arguments(
        "@postgres::policy(true, to: \"janitor\", for: \"select\")",
        "",
        "add tags: Set<String>(table: \"t\");"
    )]
    [Arguments(
        "",
        "tags: Set<String>(table: \"t\");",
        "add @postgres::policy(true, to: \"janitor\", for: \"select\");"
    )]
    public async Task A_migration_gives_no_collection_with_a_table_to_an_owner_with_a_policy_of_one_command(
        string policy,
        string member,
        string change
    )
    {
        var said = Replayed.Said(
            "create module shop; create session tenant: Int; "
                + $"create @postgres::policy(tenant == session::tenant) {policy} "
                + $"entity Customer {{ id: Int @primary; tenant: Int; {member} }}",
            $"module shop; alter entity Customer {{ {change} }}"
        );

        await Assert.That(said).Contains("policy of one command");
    }
}
