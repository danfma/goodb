using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>How the rest of a block uses the value of a <c>let</c>.</summary>
/// <param name="Reads">How many times it is read; none where it is not in the SQL.</param>
/// <param name="IsChecked">
/// Whether something names it: with no read, arguments that no body reads (103), which are held to what it is.
/// </param>
internal readonly record struct LetUse(int Reads, bool IsChecked)
{
    /// <summary>
    /// How many times the rows of a query that it names would be computed, were they written wherever they are read (107):
    /// twice, which stands for more, where one place runs again for each row of a loop that the <c>let</c> is outside of.
    /// </summary>
    public int Places { get; init; }

    /// <summary>Whether it is a value of a position (122) that the statement has in more than one place.</summary>
    public bool IsWrittenAgain { get; init; }
}

/// <summary>What reads a value more than once where it is written once.</summary>
/// <param name="ReadsOf">
/// How often a call reads each of its arguments (103), or null where it is of the database, which computes each once.
/// </param>
/// <param name="ReadsOfMember">
/// How often the computed member that is named there reads its value (106): 1 where the name is of none.
/// </param>
internal sealed record LetReaders(
    System.Func<FunctionExpression, IReadOnlyList<int>?> ReadsOf,
    System.Func<string, LocationInfo, int> ReadsOfMember
);

/// <summary>
/// How many times the value of each <c>let</c> of a block is read, which decides between writing it where it is read
/// and computing it once. A use inside an aggregate or a query in parentheses is evaluated many times, and counts twice; so
/// does one that a function written in GoodbQL reads more than once (103). What such a function does not read counts as
/// no read, and is named all the same.
/// </summary>
internal sealed class LetUses
{
    private readonly Dictionary<LetClause, LetUse> _lets = new();
    private readonly HashSet<string> _before;
    private readonly HashSet<string> _named;
    private readonly HashSet<string> _writtenAgain;
    private readonly LetReaders? _readers;
    private readonly System.Func<Expression, bool>? _mayChange;

    // A name that is here with no read is one that is only checked.
    private readonly Dictionary<string, int> _reads = new();
    private readonly Dictionary<string, int> _places = new();

    private LetUses(
        HashSet<string> before,
        HashSet<string> named,
        HashSet<string> writtenAgain,
        LetReaders? readers,
        System.Func<Expression, bool>? mayChange
    )
    {
        _before = before;
        _named = named;
        _writtenAgain = writtenAgain;
        _readers = readers;
        _mayChange = mayChange;
    }

    /// <param name="block">The block.</param>
    /// <param name="readers">What reads a value more than once where it is written once.</param>
    /// <param name="mayChange">
    /// Whether an expression calls a function of the database without <c>@pure</c>, so that the rows of a query that is read
    /// twice are held (107, 111).
    /// </param>
    /// <param name="writtenAgain">The values of a position (122) that the statement has in more than one place.</param>
    public static IReadOnlyDictionary<LetClause, LetUse> Of(
        QueryBlockModel block,
        LetReaders? readers = null,
        System.Func<Expression, bool>? mayChange = null,
        System.Func<OrderClause, IEnumerable<Expression>>? writtenAgain = null
    )
    {
        var before = block.LetsBefore.Select(x => x.Name).ToList();
        var named = before.Concat(block.Clauses.OfType<LetClause>().Select(x => x.Name));

        var again = writtenAgain is null || before.Count == 0 ? [] : NamesIn(block, writtenAgain);

        var uses = new LetUses([.. before], [.. named], [.. again], readers, mayChange);
        uses.Count(block);

        return uses._lets;
    }

    private void Count(QueryBlockModel block)
    {
        var isPaged = false;

        Count(block.Select.Expressions, weight: 1);

        // From the end, so that a value nothing reads does not count as a reader of the ones it names.
        foreach (var clause in block.Clauses.Reverse())
        {
            if (clause is LetClause let)
            {
                CountLet(let);

                continue;
            }

            // Pre-group 'let' values cannot be read after 'into g': only 'group' itself and earlier clauses read them.
            if (clause is GroupClause)
            {
                Forget(_reads);
                Forget(_places);
                Count(clause.Expressions, weight: 1);

                continue;
            }

            isPaged |= clause is SkipClause or TakeClause or PickClause;

            // The keys that order a page, or what 'pick' chooses, are written again around it.
            Count(clause.Expressions, weight: clause is OrderClause && isPaged ? 2 : 1);
        }

        if (block.LetsBefore.Count > 0)
        {
            CountBefore(block);
        }
    }

    // What is before the 'from' is outside of the loop that its clauses and its result are in, and the source is not.
    private void CountBefore(QueryBlockModel block)
    {
        foreach (var name in _before.Where(x => _places.TryGetValue(x, out var count) && count > 0))
        {
            _places[name] = 2;
        }

        Count(block.SourceQueries, weight: 1);

        foreach (var let in block.LetsBefore.Reverse())
        {
            CountLet(let);
        }
    }

    private void CountLet(LetClause let)
    {
        var isNamed = _reads.TryGetValue(let.Name, out var count);
        var places = Found(_places, let.Name);
        _reads.Remove(let.Name);
        _places.Remove(let.Name);

        _lets[let] = new LetUse(count, isNamed)
        {
            Places = places,
            IsWrittenAgain = _writtenAgain.Contains(let.Name),
        };

        if (!isNamed)
        {
            return;
        }

        // A collection is written again wherever it is used, and so is what it reads, unless its rows are held.
        var once = System.Math.Min(count, 1);
        var isRows = let.NamesCollection;

        Count(
            let.Expressions,
            _reads,
            let.Value.ReadsCollection ? count : once,
            readsSourceOnce: false
        );

        Count(
            let.Expressions,
            _places,
            isRows && !(places > 1 && _mayChange?.Invoke(let.Value) == true)
                ? System.Math.Min(places, 2)
                : once,
            readsSourceOnce: true
        );
    }

    private void Forget(Dictionary<string, int> uses)
    {
        foreach (var name in uses.Keys.Where(x => !_before.Contains(x)).ToList())
        {
            uses.Remove(name);
        }
    }

    private void Count(IEnumerable<Expression> expressions, int weight)
    {
        var written = expressions.ToList();
        Count(written, _reads, weight, readsSourceOnce: false);
        Count(written, _places, weight, readsSourceOnce: true);
    }

    // The source of a query is computed once wherever the query is, which 'readsSourceOnce' tells apart from the rest of it.
    private void Count(
        IEnumerable<Expression> expressions,
        Dictionary<string, int> uses,
        int weight,
        bool readsSourceOnce
    )
    {
        foreach (var expression in expressions)
        {
            if (FirstName(expression) is { } first)
            {
                var times = expression is NameExpression path ? ReadsAlong(path) : 1;

                uses[first] = Found(uses, first) + Within(weight, times);

                continue;
            }

            if (expression is FunctionExpression call && _readers?.ReadsOf(call) is { } reads)
            {
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var times = i < reads.Count ? reads[i] : 1;
                    Count([call.Arguments[i]], uses, Within(weight, times), readsSourceOnce);
                }

                continue;
            }

            if (expression is not SubqueryExpression query)
            {
                var times =
                    expression is PropertyExpression property && NamesLet(property)
                        ? _readers?.ReadsOfMember(property.Name, property.Location) ?? 1
                        : 1;

                Count(expression.Children, uses, Within(weight, times), readsSourceOnce);

                continue;
            }

            var outside = readsSourceOnce ? query.ReadOnce.ToList() : [];
            Count(outside, uses, weight, readsSourceOnce);
            Count(query.Children.Except(outside), uses, Within(weight, times: 2), readsSourceOnce);
        }
    }

    // What a member reads is asked of a 'let' alone: it may ask for another plan of the unit, and nothing else is counted.
    private bool NamesLet(Expression expression) =>
        expression.DescendantsAndSelf().Any(x => FirstName(x) is { } name && _named.Contains(name));

    private int ReadsAlong(NameExpression path) =>
        _readers is { } readers
        && _named.Contains(path.Segments[0].Text)
        && path.Segments.Skip(1).Any(x => readers.ReadsOfMember(x.Text, x.Location) > 1)
            ? 2
            : 1;

    // What stands after 'in' is a parameter to the parser, and may be a 'let' that names a collection.
    private static string? FirstName(Expression expression) =>
        expression switch
        {
            NameExpression name => name.Segments[0].Text,
            ParameterExpression parameter => parameter.Name,
            _ => null,
        };

    // A name stands for one thing in a query and in those inside it, so a position of any of these may read a 'let' of it.
    private static IEnumerable<string> NamesIn(
        QueryBlockModel block,
        System.Func<OrderClause, IEnumerable<Expression>> valuesOf
    ) =>
        block
            .Expressions.OfType<SubqueryExpression>()
            .Select(x => x.Query)
            .Prepend(block)
            .SelectMany(x => x.Clauses)
            .OfType<OrderClause>()
            .Where(x => x.HasPosition)
            .SelectMany(valuesOf)
            .Select(FirstName)
            .OfType<string>();

    private static int Found(Dictionary<string, int> uses, string name) =>
        uses.TryGetValue(name, out var found) ? found : 0;

    // Twice is as much as a value that is computed once has to be read, and what is not read reads nothing.
    private static int Within(int weight, int times) =>
        weight == 0 || times == 0 ? 0
        : times > 1 ? 2
        : weight;
}
