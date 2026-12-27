using Goodb.Abstractions.Querying;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Core.Tests;

// Feature 069: what is asked of a role that has a policy of one command.
public sealed class PolicedTableTests
{
    private static readonly PolicedTable Notes = new(
        "app.note",
        "app.Note",
        "note_policy",
        HoldsEverywhere: false,
        typeof(PolicedTableTests),
        "goodb: x"
    )
    {
        RolePolicies =
        [
            new RolePolicy("reads", ["janitor"], "goodb: true", ReadsValues: false)
            {
                Commands = PolicyCommands.Select,
            },
        ],
    };

    // An empty list would be no question, and let the statement through.
    [Test]
    [Arguments(PolicyCommands.None)]
    [Arguments((PolicyCommands)16)]
    [Arguments(PolicyCommands.Select | (PolicyCommands)16)]
    [Arguments(PolicyCommands.All)]
    public async Task What_is_no_known_command_is_asked_about_as_every_command(
        PolicyCommands commands
    )
    {
        await Assert.That(Notes.AskedFor(commands).Count).IsEqualTo(4);
    }

    [Test]
    public async Task No_role_is_let_through_for_no_command()
    {
        await Assert.That(Notes.RolesWithoutValues(PolicyCommands.None)).IsEmpty();
        await Assert.That(Notes.RolesWithoutValues(PolicyCommands.Delete)).IsEmpty();

        await Assert
            .That(Notes.RolesWithoutValues(PolicyCommands.Select))
            .IsEquivalentTo(["janitor"]);
    }
}
