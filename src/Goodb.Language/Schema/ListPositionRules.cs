using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What <c>index:</c> and <c>start:</c> need (034): a member of the element that can keep a position, and one way for an
/// insert to compute it.
/// </summary>
internal static class ListPositionRules
{
    /// <summary>What is wrong with the options of one list, over the entity of its elements.</summary>
    public static IEnumerable<DiagnosticInfo> Problems(ReferenceModel list, EntityModel element)
    {
        if (list.Index is not { } index)
        {
            // An 'index:' that was written and refused is reported once, not as missing too.
            if (list.Start is { } alone && !list.IsOptionRefused)
            {
                yield return UnusableStart(
                    list,
                    alone,
                    "'start:' says where the positions of 'index:' begin, and there is no 'index:'"
                );
            }

            yield break;
        }

        if (list.Order is not null)
        {
            yield return Report(
                DiagnosticDescriptors.ListWithOrderAndIndex,
                index.Location,
                list.Name
            );
        }

        if (PositionMember.Problem(index.Member, element) is { } problem)
        {
            yield return Report(
                DiagnosticDescriptors.UnusableIndexMember,
                index.Location,
                list.Name,
                index.Member,
                problem
            );

            yield break;
        }

        var type = element.Properties.First(x => x.Name == index.Member).DslType;

        if (list.Start is { } start && !LiteralTypes.Fits(start.Constant, GoodbType.From(type)))
        {
            yield return UnusableStart(
                list,
                start,
                $"'{index.Member}' is a {type}, which does not hold it"
            );
        }
    }

    /// <summary>
    /// The lists with <c>index:</c> whose positions an insert could not compute: without one reference to the owner, or
    /// two that fill one member of an element differently.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Uncomputable(IReadOnlyList<EntityModel> entities)
    {
        var tables = entities.Where(x => !x.IsAbstract).ToList();

        var lists = (
            from owner in tables
            from list in owner.References
            where list.Index is not null
            from element in tables
            where
                element.Name == list.TargetEntity
                && PositionMember.CanKeep(list.Index!.Member, element)
            select (Owner: owner, List: list, Element: element)
        ).ToList();

        var withoutSingleOwner =
            from x in lists
            let references = Backlinks.Of(x.Element, x.Owner, x.List)
            // An 'owner:' that names no reference is reported as such.
            where references.Count != 1 && x.List.Owner is null
            select UncomputablePosition(
                x.List,
                x.Element,
                references.Count == 0
                    ? $"'{x.List.Name}' of '{x.Owner.Name}' needs a reference of '{x.Element.Name}' to it, and it has none"
                    : $"'{x.List.Name}' of '{x.Owner.Name}' has to name one with 'owner:', of {Names(references)}"
            );

        var divergent =
            from x in lists
            group x by (Element: x.Element.Name, x.List.Index!.Member) into filled
            let element = filled.First().Element
            let fills = ListPosition
                .Of(element, tables)
                .Where(p => p.Member == filled.Key.Member)
                .ToList()
            where fills.Count > 1
            select UncomputablePosition(
                filled.Last().List,
                element,
                "lists fill it "
                    + string.Join(
                        " and ",
                        fills.Select(p => $"through '{p.Owner.Name}' from {p.Start}")
                    )
                    + "; give each list a member of its own"
            );

        return withoutSingleOwner.Concat(divergent);
    }

    private static string Names(IReadOnlyList<ReferenceModel> references) =>
        string.Join(", ", references.Select(x => x.Name));

    private static DiagnosticInfo UnusableStart(
        ReferenceModel list,
        CollectionStart start,
        string problem
    ) =>
        Report(
            DiagnosticDescriptors.UnusableStart,
            start.Location,
            list.Name,
            start.Constant,
            problem
        );

    private static DiagnosticInfo UncomputablePosition(
        ReferenceModel list,
        EntityModel element,
        string problem
    ) =>
        Report(
            DiagnosticDescriptors.UncomputablePosition,
            list.Index!.Location,
            element.Name,
            list.Index.Member,
            problem
        );

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] details
    ) => new(descriptor, location, new EquatableArray<string>(details));
}
