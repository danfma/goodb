using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// The computed members of a row (106) that a <c>select</c> lists by their names: they are values that the unit computes, so
/// the list is planned as one that names its values. So is a member that <c>select one</c> gives by itself (114) and that is no
/// column of one value.
/// </summary>
internal static class ComputedSelection
{
    /// <summary>The query with each of them as its value; the same query where it lists none of them.</summary>
    public static QueryModel Of(QueryModel query, CatalogEntity root, RowMembers members)
    {
        var select = query.Body.Select;

        if (
            query.ProjectionFields.Any(x =>
                members.Find(root, x.Name) is not null
                || (query.SelectsOneValue && IsOfSeveralParts(root, x.Name))
            )
        )
        {
            return With(
                query,
                select with
                {
                    Projection = new EquatableArray<SelectedMember>([]),
                    Composition = new FreeComposition(
                        new EquatableArray<CompositionMember>([
                            .. query.ProjectionFields.Select(x => Listed(x, query.Body)),
                        ])
                    ),
                }
            );
        }

        if (query.Shape is not { } shape || shape.Nodes.All(x => !IsComputed(x, root, members)))
        {
            return query;
        }

        var nodes = shape.Nodes.Select(x =>
            IsComputed(x, root, members)
                ? x with
                {
                    Value = ValueOf(query.Alias, x.Name, x.Location),
                }
                : x
        );

        return With(
            query,
            select with
            {
                Shape = new SelectShape(new EquatableArray<ShapeNode>([.. nodes])),
            }
        );
    }

    /// <summary>The computed members of the entity that the list of a query in parentheses names, each as its value.</summary>
    public static IReadOnlyList<CompositionMember> Listed(
        QueryBlockModel query,
        CatalogEntity entity,
        RowMembers members
    ) =>
        [
            .. query
                .Select.Projection.Where(x => members.Find(entity, x.Name) is not null)
                .Select(x => Listed(x, query)),
        ];

    /// <summary>Whether a node of a shape lists a computed member of the entity by its name alone.</summary>
    public static bool IsComputed(ShapeNode node, CatalogEntity entity, RowMembers members) =>
        node is { IsRef: false, Value: null } && members.Find(entity, node.Name) is not null;

    /// <summary>The member of the row that has the alias, as a unit reads it.</summary>
    public static NameExpression ValueOf(
        string alias,
        string member,
        LocationInfo location,
        bool isConditional = false
    ) =>
        new(
            new EquatableArray<NameSegment>([
                new NameSegment(alias, location),
                new NameSegment(member, location, isConditional),
            ]),
            location
        );

    private static bool IsOfSeveralParts(CatalogEntity root, string member) =>
        root.Model.StorageOf(member) is { IsReadByRows: true }
        || root.Model.References.Any(x => x.Kind == ReferenceKind.Ref && x.Name == member);

    private static CompositionMember Listed(SelectedMember member, QueryBlockModel query)
    {
        var location = member.Location ?? query.Location;

        return new CompositionMember(
            member.Name,
            ValueOf(query.Alias, member.Name, location),
            location
        );
    }

    private static QueryModel With(QueryModel query, SelectModel select) =>
        query with
        {
            Body = query.Body with { Select = select },
        };
}
