using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>How the rest of a block uses the value of a <c>let</c>.</summary>
/// <param name="Reads">How many times it is read; none where it is not in the SQL.</param>
/// <param name="IsChecked">
/// Whether something names it: with no read, arguments that no body reads (103), which are held to what it is.
/// </param>
internal readonly record struct LetUse(int Reads, bool IsChecked);

/// <summary>
/// How many times the value of each <c>let</c> of a block is read, which decides between writing it where it is read
/// and computing it once. A use inside an aggregate or a query in parentheses is evaluated many times, and counts twice; so
/// does one that a function written in GoodbQL reads more than once (103). What such a function does not read counts as
/// no read, and is named all the same.
/// </summary>
internal static class LetUses
{
    public static IReadOnlyDictionary<LetClause, LetUse> Of(
        IReadOnlyList<QueryClause> clauses,
        IEnumerable<Expression> result,
        System.Func<FunctionExpression, IReadOnlyList<int>?>? readsOf = null
    )
    {
        // A name that is here with no read is one that is only checked.
        var uses = new Dictionary<string, int>();
        var lets = new Dictionary<LetClause, LetUse>();
        var isPaged = false;

        Count(result, uses, weight: 1, readsOf);

        // From the end, so that a value nothing reads does not count as a reader of the ones it names.
        foreach (var clause in clauses.Reverse())
        {
            if (clause is LetClause let)
            {
                var isNamed = uses.TryGetValue(let.Name, out var count);
                uses.Remove(let.Name);
                lets[let] = new LetUse(count, isNamed);

                if (isNamed)
                {
                    // A collection is written again wherever it is used, and so is what it reads.
                    Count(
                        let.Expressions,
                        uses,
                        weight: let.Value.ReadsCollection ? count : System.Math.Min(count, 1),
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
            // What stands after 'in' is a parameter to the parser, and may be a 'let' that names a collection.
            var first = expression switch
            {
                NameExpression name => name.Segments[0].Text,
                ParameterExpression parameter => parameter.Name,
                _ => null,
            };

            if (first is not null)
            {
                uses[first] = (uses.TryGetValue(first, out var found) ? found : 0) + weight;
                continue;
            }

            if (expression is FunctionExpression call && readsOf?.Invoke(call) is { } reads)
            {
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var times = i < reads.Count ? reads[i] : 1;
                    Count([call.Arguments[i]], uses, Within(weight, times), readsOf);
                }

                continue;
            }

            var ofChildren = expression is SubqueryExpression ? 2 : 1;
            Count(expression.Children, uses, Within(weight, ofChildren), readsOf);
        }
    }

    // Twice is as much as a value that is computed once has to be read, and what is not read reads nothing.
    private static int Within(int weight, int times) =>
        weight == 0 || times == 0 ? 0
        : times > 1 ? 2
        : weight;
}
