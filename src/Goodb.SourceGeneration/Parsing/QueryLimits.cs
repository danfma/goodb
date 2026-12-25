using System;
using System.Collections.Generic;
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
    private const int MaxLetChain = 32;
    private const int MaxPages = 32;

    // The parts a collection has once every collection it names is written in it.
    private const int MaxExpandedParts = 4096;

    private LocationInfo? _where;
    private string? _problem;

    /// <summary>What is over a limit, and where, or null.</summary>
    public static (LocationInfo Location, string Message)? Of(
        QueryBlockModel block,
        LocationInfo at
    )
    {
        var limits = new QueryLimits();
        limits.Block(block, new Dictionary<string, Extent>(StringComparer.Ordinal), at);

        return limits._problem is { } message ? (limits._where!, message) : null;
    }

    private Extent Block(QueryBlockModel block, Dictionary<string, Extent> lets, LocationInfo at)
    {
        var total = default(Extent);
        var pages = 0;
        var isPaged = false;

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

            if (isPaged && ++pages > MaxPages)
            {
                Refuse(at, $"clauses follow a page at most {MaxPages} times");
                return total;
            }

            isPaged = false;

            foreach (var expression in clause.Expressions)
            {
                var extent = Read(expression, lets);

                if (clause is LetClause let)
                {
                    Name(let, extent, lets);
                }

                total = total.Beside(extent);
            }
        }

        return block.Select.Expressions.Aggregate(total, (all, x) => all.Beside(Read(x, lets)));
    }

    private void Name(LetClause let, Extent value, Dictionary<string, Extent> lets)
    {
        var chain = value.Chain + 1;

        if (chain > MaxLetChain)
        {
            Refuse(
                let.Location,
                $"a 'let' is made of another, which is made of another, at most {MaxLetChain} deep"
            );
        }

        // A collection is read again wherever it is used; a value is one column or is written once.
        var isCollection = let.Value.Unwrapped is SubqueryExpression or NameExpression;

        lets[let.Name] = isCollection
            ? value with
            {
                Chain = chain,
            }
            : new Extent(value.Height, chain, Queries: 0, Parts: 1);
    }

    private Extent Read(Expression expression, Dictionary<string, Extent> lets)
    {
        var extent = Measure(expression, lets);

        if (extent.Height > ExpressionParser.MaxHeight)
        {
            Refuse(
                expression.Location,
                $"with the values it names, an expression is at most {ExpressionParser.MaxHeight} levels deep"
            );
        }

        if (extent.Queries > UnitParser.MaxQueryNesting)
        {
            Refuse(
                expression.Location,
                $"queries and aggregates nest at most {UnitParser.MaxQueryNesting} deep"
            );
        }

        if (extent.Parts > MaxExpandedParts)
        {
            Refuse(
                expression.Location,
                $"with the collections it names, a query has at most {MaxExpandedParts} parts"
            );
        }

        return extent;
    }

    private Extent Measure(Expression expression, Dictionary<string, Extent> lets)
    {
        if (expression is NameExpression name)
        {
            return lets.TryGetValue(name.Segments[0].Text, out var named)
                ? named
                : new Extent(1, 0, 0, 1);
        }

        if (expression is SubqueryExpression subquery)
        {
            var inner = Block(
                subquery.Query,
                new Dictionary<string, Extent>(lets, StringComparer.Ordinal),
                subquery.Location
            );

            return inner.Within(queries: 1);
        }

        var parts = expression.Children.Aggregate(
            default(Extent),
            (all, x) => all.Beside(Measure(x, lets))
        );

        // An aggregate of a query in parentheses reads the one collection that the query is.
        var readsCollection =
            expression is CallExpression call
            && CollectionMethods.Contains(call.Method)
            && call.Receiver.Unwrapped is not SubqueryExpression;

        return parts.Within(queries: readsCollection ? 1 : 0);
    }

    private void Refuse(LocationInfo location, string message)
    {
        _where ??= location;
        _problem ??= message;
    }

    /// <summary>How far a part of a query goes: down, through names, through queries and in all.</summary>
    private readonly record struct Extent(int Height, int Chain, int Queries, int Parts)
    {
        public Extent Beside(Extent other) =>
            new(
                Math.Max(Height, other.Height),
                Math.Max(Chain, other.Chain),
                Math.Max(Queries, other.Queries),
                Parts + other.Parts
            );

        // Capped, so that what doubles with each name does not overflow on the way to being refused.
        public Extent Within(int queries) =>
            new(Height + 1, Chain, Queries + queries, Math.Min(Parts + 1, MaxExpandedParts + 1));
    }
}
