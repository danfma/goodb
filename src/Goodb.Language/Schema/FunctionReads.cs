using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// How often the parameters and the <c>let</c>s of a function are read (103), through the functions that it calls too.
/// More than once is all that decides whether a value is computed in a place of its own, so that is as far as it counts.
/// </summary>
internal static class FunctionReads
{
    public const int Many = 2;

    /// <param name="function">The function, with a result.</param>
    /// <param name="readsOf">
    /// How often a call reads each of its arguments, or null where it computes each once, as the database does.
    /// </param>
    public static IReadOnlyDictionary<string, int> Of(
        WrittenFunction function,
        System.Func<FunctionExpression, IReadOnlyList<int>?> readsOf
    )
    {
        var reads = new Dictionary<string, int>();

        Count(function.Result!, reads, 1, readsOf);

        // From the last, so that a 'let' that nothing reads is no reader of those before it.
        foreach (var let in function.Lets.Reverse())
        {
            if (reads.TryGetValue(let.Name, out var count) && count > 0)
            {
                Count(let.Value, reads, count, readsOf);
            }
        }

        return reads;
    }

    private static void Count(
        Expression expression,
        Dictionary<string, int> reads,
        int times,
        System.Func<FunctionExpression, IReadOnlyList<int>?> readsOf
    )
    {
        var pending = new Stack<(Expression Expression, int Times)>();
        pending.Push((expression, times));

        while (pending.Count > 0)
        {
            var (next, count) = pending.Pop();

            if (NameOf(next) is { } name)
            {
                reads[name] = System.Math.Min(
                    Many,
                    count + (reads.TryGetValue(name, out var found) ? found : 0)
                );
            }

            var ofArguments = next is FunctionExpression call ? readsOf(call) : null;
            var place = 0;

            foreach (var child in next.Children)
            {
                var each =
                    ofArguments is null || place >= ofArguments.Count ? 1 : ofArguments[place];

                place++;

                if (each > 0)
                {
                    pending.Push((child, System.Math.Min(Many, count * each)));
                }
            }
        }
    }

    private static string? NameOf(Expression expression) =>
        expression switch
        {
            NameExpression name => name.Segments[0].Text,
            ParameterExpression parameter => parameter.Name,
            _ => null,
        };
}
