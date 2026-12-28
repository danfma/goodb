using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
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
    public static IEnumerable<DiagnosticInfo> Problems(
        ReferenceModel list,
        EntityModel element,
        ReferenceTargets? targets = null,
        NamingConvention convention = NamingConvention.SnakeCase
    )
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

        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>>? columnsOf = targets is null
            ? null
            : r => targets.ColumnsOf(element, r, convention);

        if (PositionMember.Problem(index.Member, element, columnsOf) is { } problem)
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

        var member = element.Properties.First(x => x.Name == index.Member);

        if (
            list.Start is { } start
            && !LiteralTypes.Fits(start.Constant, GoodbType.From(member.DslType))
        )
        {
            yield return UnusableStart(
                list,
                start,
                $"'{index.Member}' is a {member.TypeName}, which does not hold it"
            );
        }
    }

    /// <summary>
    /// The lists with <c>index:</c> whose positions an insert could not compute: without one reference to the owner, or
    /// two that fill one member of an element differently.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> UnfillableLists(
        IReadOnlyList<EntityModel> entities,
        IReadOnlyList<EntityModel> reachable
    )
    {
        var tables = reachable.Where(x => !x.IsTemplate).ToList();

        // Those of the file alone are reported; what fills a member of an element is every list that is reached.
        var lists = ListPosition
            .IndexedLists(tables)
            .Where(x => entities.Any(e => e.Name == x.Owner.Name && e.Module == x.Owner.Module))
            .ToList();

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

        var positions = ListPosition.ByElement(tables);

        var divergent =
            from x in lists
            group x by (x.Element.Module, x.Element.Name, x.List.Index!.Member) into filled
            where positions.ContainsKey((filled.Key.Module, filled.Key.Name))
            let element = filled.First().Element
            let fills = positions[(filled.Key.Module, filled.Key.Name)]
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
