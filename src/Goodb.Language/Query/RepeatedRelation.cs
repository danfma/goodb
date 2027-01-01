using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>A relation that an <c>on</c> says again.</summary>
/// <param name="Path">The path that says it.</param>
/// <param name="Rest">What the <c>on</c> says more, in parts that <c>&amp;&amp;</c> joins.</param>
internal sealed record FoundRelation(string Path, IReadOnlyList<string> Rest);

/// <summary>Tells an <c>on</c> that says again what a reference or a collection says (120).</summary>
/// <remarks>
/// It compares columns and not what was written, since a whole key, its parts and the member that holds a shared one are
/// written in several ways.
/// </remarks>
internal sealed class RepeatedRelation(
    UnitScope scope,
    EntityCatalog entities,
    NamingConvention convention
)
{
    /// <summary>The one relation that the condition says whole; null where none does, or more than one.</summary>
    /// <param name="name">The name of the row that is joined.</param>
    /// <param name="alias">Its alias in the statement.</param>
    /// <param name="written">The condition.</param>
    /// <param name="condition">Its SQL.</param>
    public FoundRelation? Find(string name, string alias, JoinCondition written, SqlExpr condition)
    {
        var parts = PartsOf(written.Condition.Unwrapped, WithoutParentheses(condition), alias)
            .ToList();

        if (parts.Count != written.Parts.Count || scope.Row(name) is not { } joined)
        {
            return null;
        }

        var said = new HashSet<ColumnPair>(parts.SelectMany(x => x.Pairs));

        var found = RowsIn(written.Condition, name)
            .SelectMany(x => RelationsOf(x, joined.Entity))
            .GroupBy(x => x.Path)
            .Select(x => x.First())
            .Where(x => x.Pairs.Count > 0 && x.Pairs.All(said.Contains))
            .Take(2)
            .ToList();

        if (found.Count != 1)
        {
            return null;
        }

        var rest = parts
            .Zip(written.Parts, (part, text) => (part.Pairs, Text: text))
            .Where(x => x.Pairs.Count == 0 || !x.Pairs.All(found[0].Pairs.Contains))
            .Select(x => x.Text);

        return new FoundRelation(found[0].Path, [.. rest]);
    }

    // The parts of the condition, each with the columns that it compares when it does nothing else.
    private static IEnumerable<ConditionPart> PartsOf(
        Expression written,
        SqlExpr sql,
        string alias
    ) =>
        written is LogicalExpression { Operator: LogicalOperator.And } both
        && sql is LogicalExpr { Operator: LogicalOperator.And } and
            ? PartsOf(both.Left, and.Left, alias).Concat(PartsOf(both.Right, and.Right, alias))
            : [new ConditionPart(PairsOf(sql, alias))];

    private static IReadOnlyCollection<ColumnPair> PairsOf(SqlExpr sql, string alias)
    {
        var pairs = KeyOfRows.Conjuncts(sql).Select(x => PairOf(x, alias)).ToList();

        return pairs.Contains(null) ? [] : [.. pairs.OfType<ColumnPair>()];
    }

    private static ColumnPair? PairOf(SqlExpr sql, string alias)
    {
        if (sql is not ComparisonExpr { Operator: ComparisonOperator.Equal } equal)
        {
            return null;
        }

        return (ColumnIn(equal.Left), ColumnIn(equal.Right)) switch
        {
            ({ } left, { Alias: { } other } right) when left.Alias == alias && other != alias =>
                new ColumnPair(left.Column, other, right.Column),
            ({ Alias: { } other } left, { } right) when right.Alias == alias && other != alias =>
                new ColumnPair(right.Column, other, left.Column),
            _ => null,
        };
    }

    private static ColumnExpr? ColumnIn(SqlExpr sql) =>
        sql switch
        {
            ColumnExpr column => column,
            GroupExpr group => ColumnIn(group.Inner),
            GuardedExpr guarded => ColumnIn(guarded.Value),
            _ => null,
        };

    private static SqlExpr WithoutParentheses(SqlExpr sql) =>
        sql is GroupExpr group ? WithoutParentheses(group.Inner) : sql;

    // The rows that the condition names or goes through, other than the one that is joined.
    private IEnumerable<RowOnPath> RowsIn(Expression condition, string joined) =>
        condition
            .DescendantsAndSelf()
            .OfType<NameExpression>()
            .Where(x => x.Segments[0].Text != joined)
            .SelectMany(RowsOn);

    private IEnumerable<RowOnPath> RowsOn(NameExpression name)
    {
        if (scope.Row(name.Segments[0].Text) is not { } row)
        {
            yield break;
        }

        var hops = new List<NavigationHop>();
        var owner = row.Entity;
        var path = row.Name;

        yield return new RowOnPath(path, row.SqlAlias, owner);

        foreach (var segment in name.Segments.Skip(1))
        {
            var reference = owner.Model.References.FirstOrDefault(x => x.Name == segment.Text);

            if (
                reference is not { Kind: ReferenceKind.Ref }
                || entities.Target(owner, reference) is not { } target
                || !IsJoinable(reference, target)
            )
            {
                yield break;
            }

            hops.Add(
                new NavigationHop(
                    reference,
                    target.Model,
                    target.DefaultSchema,
                    entities.ColumnsOf(owner, reference, convention)
                )
            );

            owner = target;
            path += "." + segment.Text;

            yield return new RowOnPath(
                path,
                JoinPath.Build(hops, row, scope, convention).End.Alias,
                owner
            );
        }
    }

    private IEnumerable<Relation> RelationsOf(RowOnPath row, CatalogEntity joined)
    {
        foreach (var reference in row.Entity.Model.References)
        {
            if (
                reference.Storage is not null
                || reference.CollectionTable is not null
                || entities.Target(row.Entity, reference) is not { } target
                || target.Model != joined.Model
            )
            {
                continue;
            }

            var path = $"{row.Path}.{reference.Name}";

            if (reference.Kind != ReferenceKind.Ref)
            {
                if (ElementColumns(row.Entity, reference, target) is { } columns)
                {
                    yield return new Relation(
                        path,
                        [.. columns.Select(x => new ColumnPair(x.Column, row.Alias, x.Referenced))]
                    );
                }
            }
            else if (IsJoinable(reference, target))
            {
                yield return new Relation(
                    path,
                    [
                        .. entities
                            .ColumnsOf(row.Entity, reference, convention)
                            .Select(x => new ColumnPair(x.Referenced, row.Alias, x.Column)),
                    ]
                );
            }
        }
    }

    private IReadOnlyList<ReferenceColumn>? ElementColumns(
        CatalogEntity owner,
        ReferenceModel collection,
        CatalogEntity target
    )
    {
        var isRead =
            !collection.IsOptionRefused
            && CollectionRules.CanBeRead(
                collection,
                target.Model,
                x => entities.Target(target, x) is not null,
                x => entities.ColumnsOf(target, x, convention)
            );

        return
            isRead
            && Backlinks.Of(target.Model, owner.Model, collection) is [var backlink]
            && IsJoinable(backlink, owner)
            ? entities.ColumnsOf(target, backlink, convention)
            : null;
    }

    private static bool IsJoinable(ReferenceModel reference, CatalogEntity target) =>
        reference.HasExplicitKey || EntityColumns.HasIdentity(target.Model);

    /// <summary>A column of the joined row that is compared with one of a row before it.</summary>
    private sealed record ColumnPair(string Joined, string Alias, string Column);

    private sealed record ConditionPart(IReadOnlyCollection<ColumnPair> Pairs);

    private sealed record RowOnPath(string Path, string Alias, CatalogEntity Entity);

    private sealed record Relation(string Path, IReadOnlyCollection<ColumnPair> Pairs);
}
