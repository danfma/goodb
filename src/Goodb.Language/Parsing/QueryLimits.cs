using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Limits what a query nests without nesting in its text (026): a <c>let</c> made of another, a collection named by
/// <c>let</c>, which is written again wherever it is used, and a clause after a page, which makes the page a source.
/// The generator recurses over each, and a stack overflow takes the compiler down.
/// </summary>
internal sealed class QueryLimits
{
    /// <summary>How deep queries in parentheses and aggregates nest, in the text or through names.</summary>
    public const int MaxQueryNesting = 8;

    private const int MaxLetChain = 32;
    private const int MaxPages = 32;

    // The parts a query has once everything that is written more than once is counted each time: a collection named by
    // 'let', the value a lambda gives a name to, and the keys of an order in the pages after it.
    private const int MaxParts = 65_536;

    private LocationInfo? _where;
    private string? _problem;

    /// <summary>What is over a limit, and where, or null.</summary>
    public static (LocationInfo Location, string Message)? Of(
        QueryBlockModel block,
        LocationInfo at
    )
    {
        var limits = new QueryLimits();
        limits.Block(
            block,
            ImmutableDictionary.CreateBuilder<string, Extent>(StringComparer.Ordinal),
            at
        );

        return limits._problem is { } message ? (limits._where!, message) : null;
    }

    // Adds the names of the block to those in 'names'.
    private Extent Block(
        QueryBlockModel block,
        ImmutableDictionary<string, Extent>.Builder names,
        LocationInfo at
    )
    {
        var total = Extent.None;
        var keys = 0;
        var pages = 0;
        var isPaged = false;
        var uses = LetUses.Of([.. block.Clauses], block.Select.Expressions);

        foreach (var clause in block.Clauses)
        {
            if (_problem is not null)
            {
                return total;
            }

            if (clause is SkipClause or TakeClause)
            {
                isPaged = true;
                continue;
            }

            if (isPaged)
            {
                if (++pages > MaxPages)
                {
                    Refuse(at, $"clauses follow a page at most {MaxPages} times");

                    return total;
                }

                // The rows of the page keep their order, so its keys are written again for them.
                total = total.WithParts(keys);
                isPaged = false;
            }

            foreach (var expression in clause.Expressions)
            {
                var extent = Read(expression, names);

                var written = clause is LetClause let
                    ? Name(let, extent, uses[let], names)
                    : extent;

                keys = clause is OrderClause ? Extent.Sum(keys, extent.Parts) : keys;
                total = total.Beside(written);
            }
        }

        var results = block
            .Select.Expressions.Select(x => (Written: x, Extent: Read(x, names)))
            .ToList();

        total = results.Aggregate(total, (all, x) => all.Beside(x.Extent));
        CheckParts(total, at);

        return total with
        {
            Selected = results
                .Where(x => ReferenceEquals(x.Written, block.Select.Value))
                .Select(x => x.Extent)
                .FirstOrDefault(),
        };
    }

    // Names the value of the clause and returns what the clause writes of its own.
    private Extent Name(
        LetClause let,
        Extent value,
        int uses,
        ImmutableDictionary<string, Extent>.Builder names
    )
    {
        var chain = value.Chain + 1;

        if (chain > MaxLetChain)
        {
            Refuse(
                let.Location,
                $"a 'let' is made of another, which is made of another, at most {MaxLetChain} deep"
            );
        }

        if (let.NamesCollection && !value.IsValue)
        {
            // A collection is read again wherever it is used.
            names[let.Name] = value with
            {
                Chain = chain,
            };

            return value;
        }

        // A value read once is written where it is read, and so again at each use of a name a lambda gives to it; one
        // read twice is computed once, and is then one column.
        var parts = uses < 2 ? value.Parts : 1;

        names[let.Name] = new Extent(value.Height, chain, Queries: 0, parts, IsValue: true);

        // Read once, its parts are written there and are counted there.
        return uses < 2 ? value with { Parts = 0 } : value;
    }

    private Extent Read(Expression expression, ImmutableDictionary<string, Extent>.Builder names)
    {
        var extent = Measure(expression, names);

        if (extent.Height > ExpressionParser.MaxHeight)
        {
            Refuse(
                expression.Location,
                $"with the values it names, an expression is at most {ExpressionParser.MaxHeight} levels deep"
            );
        }

        if (extent.Queries > MaxQueryNesting)
        {
            Refuse(
                expression.Location,
                $"queries and aggregates nest at most {MaxQueryNesting} deep"
            );
        }

        CheckParts(extent, expression.Location);

        return extent;
    }

    private void CheckParts(Extent extent, LocationInfo location)
    {
        if (extent.Parts > MaxParts)
        {
            Refuse(
                location,
                $"with all that is written more than once, a query has at most {MaxParts} parts"
            );
        }
    }

    private Extent Measure(Expression expression, ImmutableDictionary<string, Extent>.Builder names)
    {
        switch (expression)
        {
            case NameExpression name:
                return names.TryGetValue(name.Segments[0].Text, out var named)
                    ? named
                    : new Extent(1, 0, 0, 1);

            case SubqueryExpression subquery:
                var inside = Apart(names);

                var block = Block(subquery.Query, inside, subquery.Location);

                return block.Within(queries: 1) with
                {
                    Selected = block.Selected,
                };

            case GroupedExpression group:
                var inner = Measure(group.Inner, names);

                return inner.Within(queries: 0) with
                {
                    Selected = inner.Selected,
                    IsValue = inner.IsValue,
                };

            case CallExpression call when CollectionMethods.Contains(call.Method):
                return Aggregate(call, names);

            default:
                return Parts(expression.Children, names).Within(queries: 0);
        }
    }

    private Extent Aggregate(CallExpression call, ImmutableDictionary<string, Extent>.Builder names)
    {
        var receiver = Measure(call.Receiver, names);
        var parts = receiver.Beside(Arguments(call, receiver.Selected, names));

        // An aggregate of a query in parentheses reads the one collection that the query is.
        var isOfQuery = call.Receiver.Unwrapped is SubqueryExpression;

        return parts.Within(queries: isOfQuery ? 0 : 1);
    }

    // The parameter of a lambda over a query that selects one value is that value, written at each use.
    private Extent Arguments(
        CallExpression call,
        Extent? selected,
        ImmutableDictionary<string, Extent>.Builder names
    )
    {
        if (call.Arguments.Count != 1 || call.Arguments[0] is not LambdaExpression lambda)
        {
            return Parts(call.Arguments, names);
        }

        if (selected is null)
        {
            return Measure(lambda.Body, names);
        }

        var inside = Apart(names);
        inside[lambda.Parameter] = selected;

        return Measure(lambda.Body, inside);
    }

    // The names to add to without changing these, which shares them instead of copying each.
    private static ImmutableDictionary<string, Extent>.Builder Apart(
        ImmutableDictionary<string, Extent>.Builder names
    ) => names.ToImmutable().ToBuilder();

    private Extent Parts(
        IEnumerable<Expression> expressions,
        ImmutableDictionary<string, Extent>.Builder names
    ) => expressions.Aggregate(Extent.None, (all, x) => all.Beside(Measure(x, names)));

    private void Refuse(LocationInfo location, string message)
    {
        _where ??= location;
        _problem ??= message;
    }

    /// <summary>
    /// How far a part of a query goes: down, through names, through queries and in all, and, of a query that selects
    /// one value, how far that value goes. <paramref name="IsValue"/> is set on the name of a value, so that another
    /// name of it is not taken for one of a collection.
    /// </summary>
    private sealed record Extent(
        int Height,
        int Chain,
        int Queries,
        int Parts,
        Extent? Selected = null,
        bool IsValue = false
    )
    {
        public static readonly Extent None = new(0, 0, 0, 0);

        // Capped, so that what doubles with each name does not overflow on the way to being refused.
        public static int Sum(int one, int other) => Math.Min(one + other, MaxParts + 1);

        public Extent Beside(Extent other) =>
            new(
                Math.Max(Height, other.Height),
                Math.Max(Chain, other.Chain),
                Math.Max(Queries, other.Queries),
                Sum(Parts, other.Parts)
            );

        public Extent WithParts(int more) => this with { Parts = Sum(Parts, more) };

        public Extent Within(int queries) =>
            new(Height + 1, Chain, Queries + queries, Sum(Parts, 1));
    }
}
