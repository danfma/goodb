using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>A member that an insert gives the next position of its owner (034).</summary>
/// <param name="Member">The member.</param>
/// <param name="Position">The list that keeps the position in it.</param>
internal sealed record PositionedMember(PropertyModel Member, ListPosition Position);

/// <summary>What an insert leaves out, by who fills it.</summary>
/// <param name="ByDatabase">The members that the database fills (<c>@generated</c>), as declared.</param>
/// <param name="BySchema">
/// The members that the statement writes as the schema says (<c>@default</c>, <c>@concurrency</c>), as declared.
/// </param>
/// <param name="ByPosition">The members that the statement computes a position for.</param>
/// <param name="ByNobody">
/// The members and references whose column is NOT NULL and that nothing fills: the insert has to assign them.
/// </param>
internal sealed record InsertOmissions(
    IReadOnlyList<PropertyModel> ByDatabase,
    IReadOnlyList<PropertyModel> BySchema,
    IReadOnlyList<PositionedMember> ByPosition,
    IReadOnlyList<string> ByNobody
)
{
    /// <summary>What a command that is no insert leaves out.</summary>
    public static InsertOmissions None { get; } = new([], [], [], []);

    /// <param name="command">The insert.</param>
    /// <param name="entity">The entity it writes.</param>
    /// <param name="positions">The members of the entity that a list keeps the position of its elements in.</param>
    public static InsertOmissions Of(
        CommandModel command,
        EntityModel entity,
        IReadOnlyList<ListPosition> positions
    )
    {
        var assigned = new HashSet<string>(
            command.Assignments.Select(x => x.Column),
            System.StringComparer.Ordinal
        );

        var left = entity.Properties.Where(x => !assigned.Contains(x.Name)).ToList();

        var positioned = positions
            .Where(x => !assigned.Contains(x.Member))
            .Join(
                entity.Properties,
                x => x.Member,
                x => x.Name,
                (position, member) => new PositionedMember(member, position)
            )
            .ToList();

        var unfilled = left.Where(x => !x.IsNullable && x.Fill == MemberFill.None)
            .Select(x => x.Name)
            .Concat(
                EntityColumns
                    .ToOne(entity)
                    .Where(x => x.IsRequired && !assigned.Contains(x.Name))
                    .Select(x => x.Name)
            )
            .Except(positioned.Select(x => x.Member.Name), System.StringComparer.Ordinal)
            .ToList();

        return new InsertOmissions(
            left.Where(x => x.Fill == MemberFill.Database).ToList(),
            left.Where(x => x.Fill is MemberFill.Version or MemberFill.Default).ToList(),
            positioned,
            unfilled
        );
    }
}
