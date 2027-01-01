using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Plans what a <c>let</c> is that stands outside of a loop (107): one before the <c>from</c>, and the name of a query
/// whose rows are read more than once.
/// </summary>
internal sealed class LetsBeforePlanner(
    UnitScope scope,
    PlanningContext context,
    CollectionPlanner collections
)
{
    /// <summary>Declares the <c>let</c>s before the <c>from</c> of a block, which read nothing of its rows.</summary>
    public void Declare(QueryBlockModel block, IReadOnlyDictionary<LetClause, LetUse> uses)
    {
        if (block.LetsBefore.Count == 0)
        {
            return;
        }

        var below = scope.RowsBelow;
        scope.RowsBelow = RowsOf(block);

        foreach (var let in block.LetsBefore)
        {
            scope.Declare(
                let.Name,
                scope.IsCollection(let.Value) ? Rows(let, uses[let]) : Value(let, uses[let])
            );
        }

        scope.RowsBelow = below;
    }

    /// <summary>The name of a collection, whose rows are held where they would be computed again and may be others.</summary>
    public LetSymbol Rows(LetClause let, LetUse use)
    {
        var named = new LetSymbol(null, let.Value, scope.ReadsAnyRow(let.Value))
        {
            Among = scope.Capture(),
            Declaration = let.Location,
        };

        // It is checked where it is used, so one that is never used is checked here.
        if (!use.IsChecked)
        {
            scope.ReadApart(() => collections.Check(let.Value));

            return named;
        }

        if (
            use.Places < 2
            || let.Value.Unwrapped is not SubqueryExpression query
            || context.DatabaseCallIn(query) is not { } call
        )
        {
            return named;
        }

        if (scope.IsInLoop)
        {
            scope.Report(
                DiagnosticDescriptors.ArgumentNotHeld,
                let.Location,
                $"'{let.Name}' calls '{call.Written}', which may give another value each time, and its rows are read more than once; they cannot be computed once for each row around it. Name the query before the main 'from', where it reads nothing of the row, or read '{let.Name}' once"
            );

            return named;
        }

        // What is only checked holds nothing.
        return !scope.IsReadApart && collections.Hold(let.Name, query) is { } held
            ? named with
            {
                Collection = held,
            }
            : named;
    }

    private LetSymbol Value(LetClause let, LetUse use)
    {
        var value =
            use.Reads == 0
                ? scope.ReadApart(() => scope.ReadBeforeLoop(let))
                : scope.ReadBeforeLoop(let);

        return new LetSymbol(use.Reads == 0 ? null : value, null, scope.ReadsAnyRow(let.Value))
        {
            Declaration = let.Location,
            Type = value?.TypeDescription,
            Checked =
                value is not null && use is { Reads: 0, IsChecked: true }
                    ? new CheckedValue(value, value, GroupedIn: null)
                    : null,
        };
    }

    private static HashSet<string> RowsOf(QueryBlockModel block)
    {
        var rows = new HashSet<string> { block.Alias };

        foreach (var clause in block.Clauses)
        {
            if (clause is JoinClause join)
            {
                rows.Add(join.Alias);
            }
        }

        return rows;
    }
}
