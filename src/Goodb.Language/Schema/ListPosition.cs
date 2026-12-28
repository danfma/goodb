using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A member of an element that a list keeps the position in, as an insert of that element fills it (034).</summary>
/// <param name="Member">The member.</param>
/// <param name="Owner">The reference of the element to the owner of the list.</param>
/// <param name="Start">The position of the first element of an owner.</param>
internal sealed record ListPosition(string Member, ReferenceModel Owner, long Start)
{
    /// <summary>
    /// Each list with <c>index:</c> of a table of <paramref name="entities"/>, with the table of its elements, where the
    /// member it names can keep a position. One whose member cannot has failed the build, and there may be no column to
    /// write.
    /// </summary>
    public static IEnumerable<(
        EntityModel Owner,
        ReferenceModel List,
        EntityModel Element
    )> IndexedLists(IEnumerable<EntityModel> entities)
    {
        var tables = entities.Where(x => !x.IsTemplate).ToList();
        var targets = ReferenceTargets.Of(tables);

        var lists =
            from owner in tables
            from list in owner.References
            where list.Index is not null
            from element in tables
            where list.Means(element)
            where
                PositionMember.CanKeep(
                    list.Index!.Member,
                    element,
                    r => targets.ColumnsOf(element, r, NamingConvention.SnakeCase)
                )
            select (owner, list, element);

        return lists;
    }

    /// <summary>
    /// What the lists of <paramref name="entities"/> say about the positions of their elements, by the name of the
    /// element, with its module, and once per distinct fill. A schema that is accepted has one for each member;
    /// <see cref="ListPositionRules"/> refuses the others.
    /// </summary>
    public static IReadOnlyDictionary<
        (string? Module, string Name),
        IReadOnlyList<ListPosition>
    > ByElement(IEnumerable<EntityModel> entities)
    {
        var positions =
            from x in IndexedLists(entities)
            let backlinks = Backlinks.Of(x.Element, x.Owner, x.List)
            where backlinks.Count == 1
            // A start that is no number has failed the build, so what stands for it does not matter.
            let position = new ListPosition(
                x.List.Index!.Member,
                backlinks[0],
                x.List.Start?.Value ?? 0
            )
            group position by (x.Element.Module, x.Element.Name);

        return positions.ToDictionary(
            x => x.Key,
            x => (IReadOnlyList<ListPosition>)[.. x.Distinct()]
        );
    }
}
