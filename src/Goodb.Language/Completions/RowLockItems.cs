using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What may be written of the row lock of a query (059).</summary>
internal static class RowLockItems
{
    // A project of SQLite alone is refused every one (ORM494), and an aggregate leaves no row to lock (ORM491).
    public static IEnumerable<Completion> Words(ExpectedRowLock expected, CompletionSubject subject)
    {
        if (subject.Entities.Settings.RunsOnSqliteAlone)
        {
            return [];
        }

        var types = new ScopeTypes(expected.Scope, subject.Catalog, subject.Module);

        var aggregates = expected
            .Clauses.SelectMany(x => x.Expressions)
            .SelectMany(x => x.DescendantsAndSelf())
            .OfType<AggregateCallExpression>();

        // What a column holds is counted in the row itself.
        return aggregates.All(x =>
            AggregateFunctions.ShapeOf(x.Kind).AcceptsColumnValues
            && types.Of(x.Argument) is ReceiverType.OfValue { Type: var type }
            && ValueCollectionType.Of(type) is not null
        )
            ? UnitItems.Words(expected.Words)
            : [];
    }

    // The side of a 'left join' that may have no row is not locked (ORM493).
    public static IEnumerable<Completion> Rows(ExpectedLockedRow expected) =>
        expected
            .Scope.Names.Where(x =>
                x is { Origin: NameOrigin.Row, MayHaveNoRow: false }
                && !expected.Written.Contains(x.Text)
            )
            .Select(UnitItems.NameOf);
}
