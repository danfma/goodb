using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Groups;

/// <summary>
/// The names of the records a unit is given, from what it says alone: the result of a select or a <c>returning</c>,
/// and one for each reference a shape follows.
/// </summary>
internal static class ResultRecords
{
    public static IEnumerable<string> Of(QueryModel query)
    {
        var result = GroupName.ResultTypeName(query.Group, Naming.ToPascalCase(query.Name));
        var lets = Lets(query.Body, query.NamedQueries);

        // A query that selects one value gives it without a wrapper record; if that value is a parenthesized
        // collection of records, its element record takes the result name.
        if (query.SelectsOneValue)
        {
            return query.Composition is { Members.Count: > 0 } single
                ? CollectionRecords(result, single.Members[0].Value, lets, omitOuterWhenInto: true)
                : [];
        }

        // With 'into', the result has no record. A nested node keeps its name whatever it builds: the reader and the
        // comparer of a collection are named after it, and what it nests is named under it.
        if (query.IsShaped)
        {
            var records = Nested(result, query.Shape!.Nodes, lets);

            return query.IntoType is null ? new[] { result }.Concat(records) : records;
        }

        if (query.IsComposed)
        {
            var nested = Composed(result, query.Composition!, lets);

            return query.IntoType is null ? new[] { result }.Concat(nested) : nested;
        }

        // The row of several queries (098) has a record of its own, as it is of no entity.
        return query.IsProjection || (query.Body.ReadsQueries && query.Body.Select.IsOfTheRow)
            ? [result]
            : [];
    }

    public static IEnumerable<string> Of(CommandModel command) =>
        command.Returning?.Kind == ReturningKind.Projection
            ? [GroupName.ResultTypeName(command.Group, Naming.ToPascalCase(command.Name))]
            : [];

    private static IEnumerable<string> Composed(
        string parent,
        FreeComposition composition,
        IReadOnlyDictionary<string, Expression> lets
    ) =>
        composition.Members.SelectMany(x =>
            x.Shape is { } shape
                ? Nested(parent, new([shape]), lets)
                : Collection(parent, x.Name, x.Value, lets)
        );

    // A member selected twice is reported as such, and is one record here.
    private static IEnumerable<string> Nested(
        string parent,
        EquatableArray<ShapeNode> nodes,
        IReadOnlyDictionary<string, Expression> lets
    ) =>
        nodes
            .Where(x => (x.IsRef && !x.IsSingleMember) || x.Value is not null)
            // The shape of an item of a map (047) is a record, as that of a reference is.
            .GroupBy(x => Naming.ToPascalCase(x.Name), System.StringComparer.Ordinal)
            .SelectMany(x =>
            {
                var node = x.First();

                if (node is { Value: { } value, IsRef: false })
                {
                    return Collection(parent, x.Key, value, lets);
                }

                var type = GroupName.NestedTypeName(parent, x.Key);

                return new[] { type }.Concat(Nested(type, node.Children, lets));
            });

    // The records of a member that is a query in parentheses; one value of each row needs none.
    private static IEnumerable<string> Collection(
        string parent,
        string member,
        Expression value,
        IReadOnlyDictionary<string, Expression> lets
    ) =>
        CollectionRecords(
            GroupName.NestedTypeName(parent, member),
            value,
            lets,
            omitOuterWhenInto: false
        );

    private static IEnumerable<string> CollectionRecords(
        string type,
        Expression value,
        IReadOnlyDictionary<string, Expression> lets,
        bool omitOuterWhenInto
    )
    {
        var written = Definition(value, lets);

        if (written is not SubqueryExpression { Query.Select: { Value: null } select } subquery)
        {
            return [];
        }

        var inner = Lets(subquery.Query);

        var nested =
            select.Shape is { } shape ? Nested(type, shape.Nodes, inner)
            : select.Composition is { } composition ? Composed(type, composition, inner)
            : [];

        return omitOuterWhenInto && select.Into is not null
            ? nested
            : new[] { type }.Concat(nested);
    }

    // What a value is, where it is the name of a 'let'.
    private static Expression Definition(
        Expression value,
        IReadOnlyDictionary<string, Expression> lets
    ) =>
        value.Unwrapped is NameExpression { Segments.Count: 1 } name
        && lets.TryGetValue(name.Segments[0].Text, out var defined)
            ? defined
            : value.Unwrapped;

    // Each 'let' names only those above it, so that none is followed further than its definition. Pre-group 'let's end
    // at 'group … into', where a post-group 'let' may reuse the same name (087).
    // The queries that are named before the 'from' (098) keep their names there.
    private static Dictionary<string, Expression> Lets(
        QueryBlockModel block,
        IEnumerable<LetClause>? namedQueries = null
    )
    {
        var named = new Dictionary<string, Expression>(System.StringComparer.Ordinal);

        foreach (var let in namedQueries ?? [])
        {
            named[let.Name] = Definition(let.Value, named);
        }

        var lets = new Dictionary<string, Expression>(named, System.StringComparer.Ordinal);

        foreach (var clause in block.Clauses)
        {
            if (clause is GroupClause)
            {
                lets = new Dictionary<string, Expression>(named, System.StringComparer.Ordinal);
                continue;
            }

            if (clause is LetClause let && !lets.ContainsKey(let.Name))
            {
                lets.Add(let.Name, Definition(let.Value, lets));
            }
        }

        return lets;
    }
}
