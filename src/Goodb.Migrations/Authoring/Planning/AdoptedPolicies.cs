using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The policies of an entity that is adopted (049), as changes that make them: <c>adopt</c> would only say that the
/// table has them. A table that does have one refuses it by its name, and nothing is applied, so what is written here
/// never leaves a table without protection unseen.
/// </summary>
internal static class AdoptedPolicies
{
    private static readonly string[] Reason =
    [
        "'adopt' makes nothing in the table, so its policy is made here. If the table has it already, as Goodb",
        "makes it, take this block out and write the policy in the 'rules' block of the 'adopt' above.",
        "PostgreSQL joins permissive policies with OR: one that the table has widens this one. Drop it in this file",
        "too, in a statement of its own after this block: postgres::sql { DROP POLICY its_name ON its_table; }",
    ];

    public static IReadOnlyList<ChangeLine> LinesOf(EntityModel adopted)
    {
        var without = adopted with { Policies = new([]) };
        var lines = PolicyLines.Between(without, adopted).Lines().ToList();

        return
        [
            lines[0] with
            {
                Comments = [.. Reason, .. lines[0].Comments ?? []],
            },
            .. lines.Skip(1),
        ];
    }
}
