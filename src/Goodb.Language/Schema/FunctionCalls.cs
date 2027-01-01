using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Which functions that are written in GoodbQL call which (103), and the circles that they make.</summary>
internal sealed class FunctionCalls
{
    private readonly Dictionary<FunctionInModule, IReadOnlyList<FunctionInModule>> _calls = new(
        ReferenceComparer.Instance
    );

    private readonly List<FunctionInModule> _calledFirst = [];

    private readonly Dictionary<FunctionInModule, List<string>> _told = new(
        ReferenceComparer.Instance
    );

    private readonly HashSet<FunctionInModule> _inACircle = new(ReferenceComparer.Instance);

    /// <param name="functions">The functions, in the order of their declarations.</param>
    /// <param name="called">Those that the body of one calls or reads.</param>
    public FunctionCalls(
        IReadOnlyList<FunctionInModule> functions,
        System.Func<FunctionInModule, IEnumerable<FunctionInModule>> called
    )
    {
        var places = new Dictionary<FunctionInModule, int>(ReferenceComparer.Instance);

        foreach (var function in functions)
        {
            places[function] = places.Count;

            _calls[function] = [.. called(function).Distinct(ReferenceComparer.Instance)];
        }

        var seen = new HashSet<FunctionInModule>(ReferenceComparer.Instance);

        foreach (var function in functions.Where(x => !seen.Contains(x)))
        {
            Follow(function, seen, places);
        }
    }

    /// <summary>Every function after those that it calls, but where they make a circle.</summary>
    public IReadOnlyList<FunctionInModule> CalledFirst => _calledFirst;

    public IReadOnlyList<FunctionInModule> Of(FunctionInModule function) => _calls[function];

    /// <summary>Whether the function is one of those that are judged together.</summary>
    public bool Has(FunctionInModule function) => _calls.ContainsKey(function);

    public bool IsInACircle(FunctionInModule function) => _inACircle.Contains(function);

    /// <summary>The path of each circle that is told at the function, which is the first of it.</summary>
    public IReadOnlyList<string> CirclesToldAt(FunctionInModule function) =>
        _told.TryGetValue(function, out var paths) ? paths : [];

    // Without recursion: a chain of calls is as long as a project makes it.
    private void Follow(
        FunctionInModule first,
        HashSet<FunctionInModule> seen,
        Dictionary<FunctionInModule, int> places
    )
    {
        var path = new List<(FunctionInModule Function, int Next)> { (first, 0) };
        var onPath = new HashSet<FunctionInModule>(ReferenceComparer.Instance) { first };
        seen.Add(first);

        while (path.Count > 0)
        {
            var (function, next) = path[path.Count - 1];
            var calls = _calls[function];

            if (next == calls.Count)
            {
                path.RemoveAt(path.Count - 1);
                onPath.Remove(function);
                _calledFirst.Add(function);

                continue;
            }

            path[path.Count - 1] = (function, next + 1);
            var called = calls[next];

            if (onPath.Contains(called))
            {
                var start = path.FindIndex(x => ReferenceEquals(x.Function, called));
                Tell([.. path.Skip(start).Select(x => x.Function)], places);
            }
            else if (seen.Add(called))
            {
                path.Add((called, 0));
                onPath.Add(called);
            }
        }
    }

    // From the first that is declared, wherever the circle was entered.
    private void Tell(
        IReadOnlyList<FunctionInModule> circle,
        Dictionary<FunctionInModule, int> places
    )
    {
        // A part of a circle that is told already says nothing new.
        var isTold = circle.All(_inACircle.Contains);
        _inACircle.UnionWith(circle);

        if (isTold)
        {
            return;
        }

        var start = Enumerable.Range(0, circle.Count).OrderBy(x => places[circle[x]]).First();

        var first = circle[start];

        var turned = circle.Skip(start).Concat(circle.Take(start)).Append(first);

        ToldAt(first)
            .Add(
                string.Join(
                    " → ",
                    turned.Select(x =>
                        x.Module == first.Module ? x.Function.Name : $"{x.Module}.{x.Function.Name}"
                    )
                )
            );
    }

    private List<string> ToldAt(FunctionInModule function)
    {
        if (!_told.TryGetValue(function, out var told))
        {
            told = [];
            _told[function] = told;
        }

        return told;
    }

    /// <summary>The expressions of a body, each with all that it is made of.</summary>
    public static IEnumerable<Expression> ExpressionsOf(FunctionInModule declared) =>
        Written(declared).SelectMany(x => x.DescendantsAndSelf());

    /// <summary>The calls that the function writes.</summary>
    public static IEnumerable<FunctionExpression> In(FunctionInModule function) =>
        ExpressionsOf(function).OfType<FunctionExpression>();

    private static IEnumerable<Expression> Written(FunctionInModule declared)
    {
        foreach (var let in declared.Function.Lets)
        {
            yield return let.Value;
        }

        if (declared.Function.Result is { } result)
        {
            yield return result;
        }
    }

    // A function is compared by all that it writes, which is asked for at every step.
    internal sealed class ReferenceComparer : IEqualityComparer<FunctionInModule>
    {
        public static ReferenceComparer Instance { get; } = new();

        public bool Equals(FunctionInModule? x, FunctionInModule? y) => ReferenceEquals(x, y);

        public int GetHashCode(FunctionInModule obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
