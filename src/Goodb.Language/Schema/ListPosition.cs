using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A member of an element that a list keeps the position in, as an insert of that element fills it (034).</summary>
/// <param name="Member">The member.</param>
/// <param name="Owner">The reference of the element to the owner of the list.</param>
/// <param name="Start">The position of the first element of an owner.</param>
internal sealed record ListPosition(string Member, ReferenceModel Owner, long Start)
{
    /// <summary>
    /// What the lists of <paramref name="entities"/> say about the positions of <paramref name="element"/>, once per
    /// distinct fill. A schema that is accepted has one for each member; <see cref="ListPositionRules"/> refuses the
    /// others.
    /// </summary>
    public static IReadOnlyList<ListPosition> Of(
        EntityModel element,
        IEnumerable<EntityModel> entities
    ) =>
        [
            .. (
                from owner in entities
                where !owner.IsAbstract
                from list in owner.References
                where list.Index is not null && list.TargetEntity == element.Name
                // One whose member cannot keep a position has failed the build, and there may be no column to write.
                where PositionMember.CanKeep(list.Index!.Member, element)
                let backlinks = Backlinks.Of(element, owner, list)
                where backlinks.Count == 1
                // A start that is no number has failed the build, so what stands for it does not matter.
                select new ListPosition(list.Index!.Member, backlinks[0], list.Start?.Value ?? 0)
            ).Distinct(),
        ];
}
