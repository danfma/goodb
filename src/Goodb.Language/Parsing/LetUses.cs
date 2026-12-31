using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// How many times the value of each <c>let</c> of a block is read, which decides between writing it where it is read
/// and computing it once. A use inside an aggregate or a query in parentheses is evaluated many times, and counts twice; so
/// does one that a function written in GoodbQL reads more than once (103).
/// </summary>
internal static class LetUses
{
    public static IReadOnlyDictionary<LetClause, int> Of(
        IReadOnlyList<QueryClause> clauses,
        IEnumerable<Expression> result,
        System.Func<FunctionExpression, IReadOnlyList<int>?>? readsOf = null
    )
    {
        var uses = new Dictionary<string, int>();
        var lets = new Dictionary<LetClause, int>();
        var isPaged = false;

        Count(result, uses, weight: 1, readsOf);

        // From the end, so that a value nothing reads does not count as a reader of the ones it names.
        foreach (var clause in clauses.Reverse())
        {
            if (clause is LetClause let)
            {
                var count = uses.TryGetValue(let.Name, out var found) ? found : 0;
                uses.Remove(let.Name);
                lets[let] = count;

                if (count > 0)
                {
                    // A collection is written again wherever it is used, and so is what it reads.
                    Count(
                        let.Expressions,
                        uses,
                        weight: let.Value.ReadsCollection ? count : 1,
                        readsOf
                    );
                }

                continue;
            }

            // Pre-group 'let' values cannot be read after 'into g': only 'group' itself and earlier clauses read them.
            if (clause is GroupClause group)
            {
                uses.Clear();
                Count(group.Expressions, uses, weight: 1, readsOf);

                continue;
            }

            isPaged |= clause is SkipClause or TakeClause or PickClause;

            // The keys that order a page, or what 'pick' chooses, are written again around it.
            Count(
                clause.Expressions,
                uses,
                weight: clause is OrderClause && isPaged ? 2 : 1,
                readsOf
            );
        }

        return lets;
    }

    private static void Count(
        IEnumerable<Expression> expressions,
        Dictionary<string, int> uses,
        int weight,
        System.Func<FunctionExpression, IReadOnlyList<int>?>? readsOf
    )
    {
        foreach (var expression in expressions)
        {
            if (expression is NameExpression name)
            {
                var first = name.Segments[0].Text;
                uses[first] = (uses.TryGetValue(first, out var found) ? found : 0) + weight;
                continue;
            }

            if (expression is FunctionExpression call && readsOf?.Invoke(call) is { } reads)
            {
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var isReadAgain = i < reads.Count && reads[i] > 1;
                    Count([call.Arguments[i]], uses, isReadAgain ? 2 : weight, readsOf);
                }

                continue;
            }

            var isRepeated = expression is SubqueryExpression;
            Count(expression.Children, uses, isRepeated ? 2 : weight, readsOf);
        }
    }
}
