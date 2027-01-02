using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What may be written of the row lock of a query (059).</summary>
internal static class RowLockItems
{
    public static IEnumerable<Completion> Words(
        ExpectedRowLock expected,
        CompletionSubject subject
    ) =>
        TakesLock(expected.Scope, expected.Clauses, subject) ? UnitItems.Words(expected.Words) : [];

    /// <summary>The rows that a lock may name, or the references that go on from what is written of one (121).</summary>
    public static IEnumerable<Completion> Rows(
        ExpectedLockedRow expected,
        CompletionSubject subject
    )
    {
        if (!TakesLock(expected.Scope, expected.Clauses, subject))
        {
            return [];
        }

        // The side of a 'left join' that may have no row is not locked (ORM493).
        var rows = expected
            .Scope.Names.Where(x => x is { Origin: NameOrigin.Row, MayHaveNoRow: false })
            .ToList();

        if (expected.Path.Count > 0)
        {
            return rows.Any(x => x.Text == expected.Path[0].Text)
                ? References(expected, [.. expected.Path.Select(x => x.Text)], subject)
                : [];
        }

        // One that is locked may still lead to another.
        return rows.Where(x =>
                !expected.Locked.Contains(x.Text) || References(expected, [x.Text], subject).Any()
            )
            .Select(UnitItems.NameOf);
    }

    // A project of SQLite alone is refused every one (ORM494), and an aggregate leaves no row to lock (ORM491), but for
    // the 'any' and 'all' of a 'where'.
    private static bool TakesLock(
        CursorScope scope,
        IReadOnlyList<QueryClause> clauses,
        CompletionSubject subject
    )
    {
        if (subject.Entities.Settings.RunsOnSqliteAlone)
        {
            return false;
        }

        var types = new ScopeTypes(scope, subject.Catalog, subject.Module);
        var pending = new Stack<(Expression Expr, ScopeTypes Types)>();

        foreach (var clause in clauses)
        {
            foreach (var expr in clause.Expressions)
            {
                pending.Push((expr, types));
            }
        }

        // What a column holds is counted in the row itself, including inside 'any' and 'all'.
        while (pending.Count > 0)
        {
            var (expr, currentTypes) = pending.Pop();

            if (
                expr is AggregateCallExpression call
                && !RowLockRefusals.AsksOtherRows(call, clauses)
                && !(
                    AggregateFunctions.ShapeOf(call.Kind).AcceptsColumnValues
                    && currentTypes.Of(call.Argument) is ReceiverType.OfValue { Type: var type }
                    && ValueCollectionType.Of(type) is not null
                )
            )
            {
                return false;
            }

            var childTypes = expr is SubqueryExpression subquery
                ? currentTypes.Inside(subquery.Query)
                : currentTypes;

            foreach (var child in expr.Children)
            {
                pending.Push((child, childTypes));
            }
        }

        return true;
    }

    // What an optional reference leads to may be missing, and a view has no row of its own.
    private static IEnumerable<Completion> References(
        ExpectedLockedRow expected,
        string[] path,
        CompletionSubject subject
    )
    {
        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);
        var entity = types.RowOf(path[0]);

        foreach (var name in path.Skip(1))
        {
            entity = Led(entity, name, subject);
        }

        if (entity is null)
        {
            return [];
        }

        var written = string.Join(".", path) + ".";

        return MemberItems
            .ToOneReferences(entity, subject)
            .Where(x =>
                Led(entity, x.Label, subject) is not null
                && !expected.Locked.Contains(written + x.Label)
            );
    }

    private static CatalogEntity? Led(
        CatalogEntity? entity,
        string name,
        CompletionSubject subject
    ) =>
        entity?.Model.References.FirstOrDefault(x => x.Name == name)
            is { Kind: ReferenceKind.Ref, IsRequired: true } reference
        && subject.Catalog.Target(entity, reference) is { Model.IsView: false } target
            ? target
            : null;
}
