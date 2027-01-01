using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Tells whether two aliases of a query are one row, whatever the data: two joins that are held to one key of one row, as
/// that of <c>join o in Owner on o.id == j.owner.id</c> and the one that the path <c>j.owner</c> makes, or one held to the
/// key of the other (121).
/// </summary>
internal sealed class LockedRows(
    UnitScope scope,
    PlanningContext context,
    IReadOnlyCollection<Stage> stages
)
{
    private static readonly SqlRewriter WithoutGroups = new(x => x) { DropsGroups = true };

    /// <summary>Whether <paramref name="first"/> and <paramref name="second"/> are the same row.</summary>
    public bool AreOne(string first, string second)
    {
        if (first == second)
        {
            return true;
        }

        if (TableOf(first) is not { } table || table != TableOf(second))
        {
            return false;
        }

        var ofFirst = MatchesOf(first);
        var ofSecond = MatchesOf(second);

        // Each is held to one value of a third row, or one of them to the column of the other.
        var shared = ofFirst
            .Where(x => ofSecond.Any(y => x.Column == y.Column && IsSameValue(x.Value, y.Value)))
            .Concat(ofFirst.Where(x => IsColumnOf(second, x)))
            .Concat(ofSecond.Where(x => IsColumnOf(first, x)))
            .Select(x => x.Column)
            .ToList();

        return KeysOf(first).Concat(KeysOf(second)).Any(key => key.All(shared.Contains));
    }

    private TableRef? TableOf(string alias) =>
        JoinOf(alias)?.Target.Table
        ?? (
            RowOf(alias) is { Entity: var entity }
                ? EntityTables.Of(entity.Model, entity.DefaultSchema, context.Convention)
                : null
        );

    private RowSymbol? RowOf(string alias) => scope.Rows.FirstOrDefault(x => x.SqlAlias == alias);

    private SqlJoin? JoinOf(string alias) =>
        stages
            .SelectMany(x => x.FilterJoins.Concat(x.Steps.OfType<SqlJoin>()))
            .FirstOrDefault(x => x.Target.Alias == alias);

    private bool IsSameValue(ColumnExpr first, ColumnExpr second) =>
        first.Column == second.Column
        && first.Alias is { } one
        && second.Alias is { } other
        && AreOne(one, other);

    private bool IsColumnOf(string alias, (string Column, ColumnExpr Value) match) =>
        match.Column == match.Value.Column && match.Value.Alias is { } row && AreOne(row, alias);

    private List<(string Column, ColumnExpr Value)> MatchesOf(string alias) =>
        JoinOf(alias) is { } join ? [.. Matches(join)] : [];

    // A reference holds a key of what it leads to, and a row of a 'join' has those of its entity.
    private IEnumerable<IReadOnlyList<string>> KeysOf(string alias)
    {
        var reference = stages
            .SelectMany(x => x.FilterJoins)
            .FirstOrDefault(x => x.Target.Alias == alias);

        if (reference is not null)
        {
            return
            [
                [.. Matches(reference).Select(x => x.Column)],
            ];
        }

        return RowOf(alias) is not { } row
            ? []
            : KeyOfRows
                .Of(row.Entity, context.Entities, context.Convention)
                .Where(x => x.Conditions.Count == 0 && x.Parts.All(part => part is ColumnExpr))
                .Select(x =>
                    (IReadOnlyList<string>)
                        [.. x.Parts.Cast<ColumnExpr>().Select(part => part.Column)]
                );
    }

    // The columns of the row that is joined, each with the one that it is equal to.
    private static IEnumerable<(string Column, ColumnExpr Value)> Matches(SqlJoin join)
    {
        foreach (var condition in KeyOfRows.Conjuncts(WithoutGroups.Rewrite(join.On)))
        {
            if (
                condition
                is not ComparisonExpr
                {
                    Operator: ComparisonOperator.Equal,
                    Left: ColumnExpr left,
                    Right: ColumnExpr right
                }
            )
            {
                continue;
            }

            if (left.Alias == join.Target.Alias && right.Alias != left.Alias)
            {
                yield return (left.Column, right);
            }
            else if (right.Alias == join.Target.Alias && left.Alias != right.Alias)
            {
                yield return (right.Column, left);
            }
        }
    }
}
