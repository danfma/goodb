using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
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
/// The members that the schema gives a value (<c>@default</c>, <c>@concurrency</c>), as declared.
/// </param>
/// <param name="ByPosition">The members that the statement computes a position for.</param>
/// <param name="ByNobody">
/// The members and references whose column is NOT NULL and that nothing fills: the insert has to assign them. Not a
/// reference that the schema refuses, which has no column to fill.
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

    /// <summary>What a command leaves out: nothing, unless it is an insert.</summary>
    /// <param name="command">The command.</param>
    /// <param name="root">The entity it writes.</param>
    /// <param name="entities">The catalog of entities, to resolve shared-part references.</param>
    /// <param name="convention">The naming convention.</param>
    public static InsertOmissions Of(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        if (command.Kind != CommandKind.Insert)
        {
            return None;
        }

        var entity = root.Model;
        var positions = entities.PositionsOf(root);

        var assigned = new HashSet<string>(
            command.Assignments.Select(x => x.Column),
            System.StringComparer.Ordinal
        );

        var left = entity.Properties.Where(x => !assigned.Contains(x.Name)).ToList();

        var positioned = (
            from position in positions
            where !assigned.Contains(position.Member)
            let member = entity.Properties.FirstOrDefault(x => x.Name == position.Member)
            where member is not null
            select new PositionedMember(member, position)
        ).ToList();

        var unfilled = left.Where(x => !x.IsNullable && x.Fill == MemberFill.None)
            .Select(x => x.Name)
            .Concat(
                EntityColumns
                    .ToOne(entity)
                    .Where(x =>
                        x.IsRequired
                        && !x.IsRefused
                        && !ReferenceAssignmentShape.HasNoOwnColumns(root, x, entities, convention)
                        && !assigned.Contains(x.Name)
                    )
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
