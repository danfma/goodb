using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// A <c>??</c> beside a comparison without parentheses, as <c>a == b ?? c</c>, and what it says with them:
/// <c>a == (b ?? c)</c> (#434). The comparison is read first, as in C#.
/// </summary>
internal sealed class ComparedFallback
{
    private readonly ComparisonExpression _comparison;
    private readonly bool _isBefore;

    private ComparedFallback(
        ComparisonExpression comparison,
        bool isBefore,
        Expression value,
        Expression fallback,
        LocationInfo location
    )
    {
        _comparison = comparison;
        _isBefore = isBefore;
        Value = value;
        Fallback = fallback;
        Location = location;
    }

    /// <summary>What the parentheses hold before <c>??</c>.</summary>
    public Expression Value { get; }

    /// <summary>What they hold after it.</summary>
    public Expression Fallback { get; }

    /// <summary>What the two are compared with.</summary>
    public Expression Other => _isBefore ? _comparison.Left : _comparison.Right;

    /// <summary>The operator of the comparison.</summary>
    public string Operator => _comparison.Operator.Symbol();

    /// <summary>Where the <c>??</c> is.</summary>
    public LocationInfo Location { get; }

    /// <summary>The comparison with the parentheses.</summary>
    public string Text
    {
        get
        {
            var held = $"({ExpressionText.Shown(Value)} ?? {ExpressionText.Shown(Fallback)})";
            var other = ExpressionText.Shown(Other);

            return _isBefore ? $"{other} {Operator} {held}" : $"{held} {Operator} {other}";
        }
    }

    // A literal needs no fallback, and a '??' in a part may be one of these itself: each would be read more often than the
    // one around it.
    private bool IsUnclear =>
        Value.Unwrapped is LiteralExpression
        || new[] { Value, Fallback, Other }
            .SelectMany(x => x.DescendantsAndSelf())
            .OfType<CoalesceExpression>()
            .Any(x => x.Left.Unwrapped is not (NameExpression or ParameterExpression));

    /// <summary>The comparison right before or right after the <c>??</c>, or null where there is none or are two.</summary>
    public static ComparedFallback? Of(CoalesceExpression coalesce)
    {
        // '??=' has its member before it, and a fallback in parentheses says what it means.
        if (coalesce.IsAssignment)
        {
            return null;
        }

        var before = Last(coalesce.Left) as ComparisonExpression;
        var (fallback, after) = First(coalesce.Right);

        var compared = (before, after) switch
        {
            ({ } x, null) => new ComparedFallback(
                x,
                isBefore: true,
                x.Right,
                fallback,
                coalesce.Location
            ),
            (null, { } x) => new ComparedFallback(
                x,
                isBefore: false,
                Last(coalesce.Left),
                fallback,
                coalesce.Location
            ),
            _ => null,
        };

        return compared is null || compared.IsUnclear ? null : compared;
    }

    private static Expression Last(Expression expression) =>
        expression is LogicalExpression x ? Last(x.Right) : expression;

    private static (Expression Fallback, ComparisonExpression? Compared) First(
        Expression expression
    )
    {
        switch (expression)
        {
            case LogicalExpression x:
                return First(x.Left);
            case ComparisonExpression x:
                return (x.Left, x);
            case CoalesceExpression x:
                var (fallback, compared) = First(x.Right);

                return (x with { Right = fallback }, compared);
            default:
                return (expression, null);
        }
    }
}
