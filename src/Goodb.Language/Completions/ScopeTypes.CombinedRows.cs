using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The row of several queries that are one source (098), from what each of them selects.</summary>
internal sealed partial class ScopeTypes
{
    private CatalogEntity RowOf(IReadOnlyList<SubqueryExpression> queries, string alias) =>
        CombinedRow.Of(alias, MembersOf(queries), module);

    private List<PropertyModel> MembersOf(IReadOnlyList<SubqueryExpression> queries)
    {
        if (_depth >= MaxDepth)
        {
            return [];
        }

        _depth++;
        var selected = queries.SelectMany(x => SelectedBy(x.Query)).ToList();
        _depth--;

        return [.. selected.GroupBy(x => x.Name).Select(MemberOfAll)];
    }

    private static PropertyModel MemberOfAll(IGrouping<string, SelectedMemberType> sides)
    {
        var type = TypeOfAll(sides);

        return new PropertyModel(
            sides.Key,
            type,
            TypeMap.TryMap(type, out var clrType) ? clrType : string.Empty,
            IsNullable: sides.Any(x => x.IsNullable),
            IsPrimary: false,
            IsConcurrency: false
        );
    }

    // A member whose type is not known yet, as one that is 'null' so far, is taken for a text.
    private static GoodbType TypeOfAll(IEnumerable<SelectedMemberType> sides) =>
        sides
            .Select(x => x.Type)
            .OfType<GoodbType>()
            .Aggregate(
                (GoodbType?)null,
                (known, x) => known is { } before ? before.WiderWith(x) ?? before : x
            )
        ?? GoodbType.From("String");

    private IEnumerable<SelectedMemberType> SelectedBy(QueryBlockModel query)
    {
        var types = Inside(query, query.SourceSegments);
        var select = query.Select;

        if (select.Composition is { } composition)
        {
            return composition.Members.Select(x => types.Selected(x.Name, x.Value));
        }

        if (select.Shape is { } shape)
        {
            return shape
                .Nodes.Where(x => !x.IsRef)
                .Select(x => types.Selected(x.Name, x.Value ?? MemberOfRow(query, x.Name)));
        }

        if (select.Projection.Count > 0)
        {
            return select.Projection.Select(x =>
                types.Selected(x.Name, MemberOfRow(query, x.Name))
            );
        }

        // 'select e' of a row that is itself one of several queries.
        return query.ReadsQueries && select.Value is null
            ? MembersOf(query.SourceQueries)
                .Select(x => new SelectedMemberType(
                    x.Name,
                    GoodbType.From(x.DslType),
                    x.IsNullable
                ))
            : [];
    }

    private SelectedMemberType Selected(string name, Expression value) =>
        new(
            name,
            ValueTypeOf(value) is { } type ? GoodbType.From(type) : null,
            value is NullExpression || IsNullable(value)
        );

    private static NameExpression MemberOfRow(QueryBlockModel query, string member) =>
        new(
            new EquatableArray<NameSegment>([
                new NameSegment(query.Alias, query.Location),
                new NameSegment(member, query.Location),
            ]),
            query.Location
        );

    private readonly record struct SelectedMemberType(
        string Name,
        GoodbType? Type,
        bool IsNullable
    );
}
