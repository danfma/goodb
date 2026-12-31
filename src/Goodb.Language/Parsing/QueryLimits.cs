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

    /// <summary>How many queries are the source of one (098). SQLite takes 500 in a <c>UNION ALL</c>.</summary>
    public const int MaxSourceQueries = 64;

    /// <summary>
    /// How many queries are a source in one unit (098). One that has a name is counted, with all that is in it, wherever
    /// the name is a source: names of names would multiply. Any other reading of the name, as <c>count(name)</c>, is
    /// held by <see cref="MaxParts"/>, as that of every collection that a <c>let</c> names.
    /// </summary>
    public const int MaxSourceQueriesOfUnit = 256;

    private const int MaxLetChain = 32;
    private const int MaxPages = 32;

    // The parts a query has once everything that is written more than once is counted each time: a collection named by
    // 'let', a value read across nested queries, and the keys of an order in the pages after it.
    private const int MaxParts = 65_536;

    private LocationInfo? _where;
    private string? _problem;

    /// <summary>What is over a limit, and where, or null.</summary>
    public static (LocationInfo Location, string Message)? Of(
        QueryBlockModel block,
        LocationInfo at,
        IEnumerable<LetClause>? namedQueries = null
    )
    {
        var limits = new QueryLimits();
        var names = ImmutableDictionary.CreateBuilder<string, Extent>(StringComparer.Ordinal);

        foreach (var named in namedQueries ?? [])
        {
            limits.Name(
                named,
                limits.Read(named.Value, names),
                uses: 0,
                isGrouped: false,
                names,
                []
            );
        }

        limits.Block(block, names, at);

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
        var isGrouped = false;
        var localLets = new List<string>();
        var uses = LetUses.Of([.. block.Clauses], block.Select.Expressions);

        if (
            block.IsLetSource
            && block.SourceSegments.Count == 1
            && names.TryGetValue(block.SourceSegments[0].Text, out var sourceExtent)
        )
        {
            total = total.Beside(sourceExtent);

            if (sourceExtent.Selected is { } selectedValue)
            {
                names[block.Alias] = selectedValue;
            }
        }

        foreach (var query in block.SourceQueries)
        {
            total = total.Beside(Read(query, Apart(names)));
        }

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
                    Refuse(at, $"clauses follow a page or a 'pick' at most {MaxPages} times");

                    return total;
                }

                // The rows of the page keep their order, so its keys are written again for them.
                total = total.WithParts(keys);
                isPaged = false;
                isGrouped = false;
            }

            foreach (var expression in clause.Expressions)
            {
                var extent = Read(expression, names);

                var written = clause is LetClause let
                    ? Name(let, extent, uses[let].Reads, isGrouped, names, localLets)
                    : extent;

                keys = clause is OrderClause ? Extent.Sum(keys, extent.Parts) : keys;
                total = total.Beside(written);
            }

            // The rows that 'pick' chooses are a source for what follows, as those of a page are (094).
            if (clause is PickClause)
            {
                isPaged = true;
            }

            if (clause is GroupClause)
            {
                foreach (var local in localLets)
                {
                    names.Remove(local);
                }

                localLets.Clear();
                isGrouped = true;
                keys = 0;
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
        bool isGrouped,
        ImmutableDictionary<string, Extent>.Builder names,
        List<string> localLets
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

        localLets.Add(let.Name);

        if (let.NamesCollection && !value.IsValue)
        {
            // A collection is read again wherever it is used.
            names[let.Name] = value with
            {
                Chain = chain,
            };

            return value;
        }

        // A value read once — or any post-group 'let' (which is inlined rather than computed in a LATERAL join) —
        // carries its full parts into every use so chained post-group 'let's stay bounded by MaxParts.
        var isInlined = uses < 2 || isGrouped;
        var parts = isInlined ? value.Parts : 1;

        names[let.Name] = new Extent(value.Height, chain, Queries: 0, parts, IsValue: true);

        // Inlined values have their parts counted at each use.
        return isInlined ? value with { Parts = 0 } : value;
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
            case NameExpression path:
                return names.TryGetValue(path.Segments[0].Text, out var named)
                    ? named
                    : new Extent(1, 0, 0, 1);

            // What it nests was measured at its 'let', among the names that are there.
            case SubqueryExpression { ReadBy: { } name }:
                return Measure(name, names);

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

            case AggregateCallExpression aggregate:
                return AggregateCall(aggregate, names);

            default:
                return Parts(expression.Children, names).Within(queries: 0);
        }
    }

    private Extent AggregateCall(
        AggregateCallExpression aggregate,
        ImmutableDictionary<string, Extent>.Builder names
    )
    {
        var argument = Measure(aggregate.Argument, names);

        // An aggregate over an inline query reads the one collection that the query is.
        var isOfQuery = aggregate.Argument.Unwrapped is SubqueryExpression;

        return argument.Within(queries: isOfQuery ? 0 : 1);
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
