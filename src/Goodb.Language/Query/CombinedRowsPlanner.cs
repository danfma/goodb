using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The rows of several queries as one source (098).</summary>
/// <param name="Source">The source of the statement.</param>
/// <param name="Row">What a row of it is: an entity of no table, with the members that every query selects.</param>
internal sealed record CombinedRows(CombinedSource Source, CatalogEntity Row);

/// <summary>
/// Plans the queries that are the source of another one (098). Each is planned as any query in parentheses is, and what
/// they select is matched by name into the members of one row.
/// </summary>
internal sealed class CombinedRowsPlanner(
    UnitScope scope,
    PlanningContext context,
    CollectionPlanner collections
)
{
    /// <summary>Why the rows of one query by itself are computed once (107), which the refusals begin with.</summary>
    public string? HeldFor { get; init; }

    /// <summary>The name of that query.</summary>
    public string? Named { get; init; }

    /// <summary>Returns the rows, or <see langword="null"/> after reporting why the queries do not give one list.</summary>
    /// <param name="queries">The queries, which are planned among the names that are in scope.</param>
    /// <param name="alias">The name that the row has in the query around them.</param>
    /// <param name="sqlAlias">Its alias in the statement.</param>
    public CombinedRows? Plan(
        EquatableArray<SubqueryExpression> queries,
        string alias,
        string sqlAlias
    )
    {
        var errorsBefore = context.Errors;
        var planned = new List<PlannedQueryRows>();

        foreach (var query in queries)
        {
            if (PlanQuery(query) is { } rows)
            {
                planned.Add(rows);
            }
        }

        if (
            planned.Count < queries.Count
            || context.Errors > errorsBefore
            || context.IsUnreadable
            || new CombinedMembers(scope, context).Match(planned) is not { } members
        )
        {
            return null;
        }

        var blocks = planned.Select(x => x.Assemble(members)).ToList();

        foreach (var block in blocks)
        {
            context.CheckDistinct(block);
        }

        var source = new CombinedSource(
            new EquatableArray<SelectBlock>([.. blocks]),
            sqlAlias,
            new EquatableArray<CombinedColumn>([
                .. members.Select(x => new CombinedColumn(x.Name, x.Stored)),
            ])
        );

        return new CombinedRows(source, CombinedRow.Of(alias, members, context.Module));
    }

    /// <summary>
    /// The rows of one query by itself (107), in the order that it gives them, and their members; or <see langword="null"/>
    /// after reporting why it selects no row of values.
    /// </summary>
    public (SelectBlock Block, IReadOnlyList<PropertyModel> Members)? PlanAlone(
        SubqueryExpression query
    )
    {
        var errorsBefore = context.Errors;

        return
            PlanQuery(query) is { } rows
            && context.Errors == errorsBefore
            && !context.IsUnreadable
            && new CombinedMembers(scope, context).Match([rows]) is { } members
            ? (rows.AssembleInOrder(members), members)
            : null;
    }

    // The clauses of the query and the values that it selects, each not yet of the type of the member.
    private PlannedQueryRows? PlanQuery(SubqueryExpression query)
    {
        // By its name it is planned among the names of its 'let', whatever has them where it is read.
        if (
            collections.Open(query.ReadBy ?? (Expression)query, rowName: null)
            is not { Query: { } block } rows
        )
        {
            return null;
        }

        try
        {
            if (MembersOf(block, rows) is not { } members)
            {
                return null;
            }

            var joins = new List<SqlJoin>();
            scope.Joins = joins;

            var selected = members.Select(x => Select(x)).OfType<SelectedValue>().ToList();

            return selected.Count == members.Count
                ? new PlannedQueryRows(block, rows, joins, selected)
                : null;
        }
        finally
        {
            scope.Leave(rows.Outer);
        }
    }

    // What the query names, as 'name = value'.
    private List<CompositionMember>? MembersOf(QueryBlockModel query, CollectionRows rows)
    {
        var select = query.Select;

        if (select.Shape is { } shape)
        {
            return MembersOf(shape, rows);
        }

        if (select.Composition is { } composition)
        {
            var nested = composition.Members.FirstOrDefault(x => x.Shape is not null);

            if (nested is null)
            {
                return [.. composition.Members];
            }

            Refuse(
                nested.Location,
                $"'{nested.Name}' is a row; select each of its values as a member"
            );

            return null;
        }

        if (select.Projection.Count > 0)
        {
            return
            [
                .. select.Projection.Select(x =>
                {
                    var value = ShapePlanner.RowMember(rows, x);

                    return new CompositionMember(x.Name, value, value.Location);
                }),
            ];
        }

        Refuse(
            query.Location,
            "the queries of a source are matched by the names of their members; name them, as in 'select { "
                + rows.Name
                + ".id }'"
        );

        return null;
    }

    private List<CompositionMember>? MembersOf(SelectShape shape, CollectionRows rows)
    {
        var members = new List<CompositionMember>();

        foreach (var node in shape.Nodes)
        {
            if (node.IsRef || node.Children.Count > 0)
            {
                Refuse(
                    node.Location,
                    $"'{node.Name}' is no value; select each of its values as a member"
                );

                return null;
            }

            var value =
                node.Value
                ?? ShapePlanner.RowMember(rows, new SelectedMember(node.Name, node.Location));

            members.Add(new CompositionMember(node.Name, value, node.Location));
        }

        return members;
    }

    private SelectedValue? Select(CompositionMember member)
    {
        var value = member.Value;

        if (value is NullExpression)
        {
            return new SelectedValue(member, null);
        }

        if (scope.IsWholeItem(value) || scope.IsReadValues(value) || scope.IsCollection(value))
        {
            Refuse(
                member.Location,
                $"'{member.Name}' is a collection or an item of one; select values alone"
            );

            return null;
        }

        if (scope.IsKey(value.Unwrapped))
        {
            Refuse(
                member.Location,
                $"'{member.Name}' is the key of a reference; select a part of it, as '{member.Name} = {KeyPartOf(value)}'"
            );

            return null;
        }

        // What it is written as depends on the type of the other queries.
        if (PredicateTranslator.IsLiteral(value))
        {
            return new SelectedValue(member, null);
        }

        return new PredicateTranslator(scope).Read(value) is { } operand
            ? new SelectedValue(member, operand)
            : null;
    }

    private string KeyPartOf(Expression value) =>
        value.Unwrapped is NameExpression path
            ? scope.ExampleKeyPart(path) ?? path.Path + ".id"
            : "…";

    private void Refuse(LocationInfo location, string problem)
    {
        if (HeldFor is null)
        {
            context.Report(DiagnosticDescriptors.InvalidSourceQuery, location, problem);

            return;
        }

        scope.Report(
            DiagnosticDescriptors.ArgumentNotHeld,
            location,
            $"{HeldFor}, which only values can be: {problem}, or read '{Named}' once"
        );
    }
}

/// <summary>A value that one of the queries selects.</summary>
/// <param name="Member">The member as written.</param>
/// <param name="Value">The value; null for one that takes its type from the other queries, a literal or <c>null</c>.</param>
internal sealed record SelectedValue(CompositionMember Member, Operand? Value)
{
    public string Name => Member.Name;

    public bool IsNull => Member.Value is NullExpression;
}

/// <summary>One of the queries, planned up to the types of what it selects.</summary>
internal sealed record PlannedQueryRows(
    QueryBlockModel Query,
    CollectionRows Rows,
    IReadOnlyList<SqlJoin> Joins,
    List<SelectedValue> Values
)
{
    /// <summary>The query as a block, with its columns in the order of <paramref name="members"/>.</summary>
    public SelectBlock Assemble(IReadOnlyList<PropertyModel> members) =>
        CollectionPlanner.Unordered(AssembleInOrder(members));

    /// <inheritdoc cref="Assemble"/>
    public SelectBlock AssembleInOrder(IReadOnlyList<PropertyModel> members) =>
        Rows.Stages.Assemble(
            Rows.Table,
            Rows.Alias,
            new Selection([.. members.Select(Item)], Joins, []) { Distinct = Query.Select.Distinct }
        );

    private ExpressionItem Item(PropertyModel member)
    {
        var value = Values.First(x => x.Name == member.Name).Value;
        var type = value?.Type ?? member.Stored.Value;
        var sql = value is null ? new NullExpr() : PredicateTranslator.Output(value);

        // Named even where the column has that name: a block that is sealed around it may give the column another one.
        return new ExpressionItem(sql, member.Name) { ValueType = type };
    }
}
