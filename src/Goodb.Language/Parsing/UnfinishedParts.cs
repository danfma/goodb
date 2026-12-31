using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// What the parser could not take of a unit that it kept, whose syntax error already says so (036). An assignment that
/// was left out is marked on its command and on its <c>on conflict</c>, where the rules of completeness read it.
/// </summary>
/// <param name="Parameters">Whether a parameter of the list was left out.</param>
/// <param name="End">The last thing written, where the text ends right after it.</param>
internal sealed record UnfinishedParts(bool Parameters, CutShortEnd? End)
{
    public static UnfinishedParts None { get; } = new(false, null);

    /// <summary>
    /// Those left out for their type, which is none. The rules that do not read the type are asked about them all the
    /// same.
    /// </summary>
    public EquatableArray<QueryParameter> Untyped { get; init; }

    /// <summary>
    /// Whether a form that was removed (105) is written in it, which the parser reported and read as the one that took its
    /// place: nothing else is said of the unit until it is rewritten.
    /// </summary>
    public bool HasRemovedForms { get; init; }

    /// <summary>Whether nothing of the unit is missing or is a form that was removed.</summary>
    public bool IsNothing => !Parameters && End is null && !HasRemovedForms;
}

/// <summary>
/// The expression that the text ends after, which what was to follow would have made part of a longer one.
/// </summary>
/// <param name="From">Where it starts.</param>
/// <param name="OperandFrom">Where the last of what it joins by <c>&amp;&amp;</c> and <c>||</c> starts.</param>
/// <param name="PathFrom">
/// Where the path that ends it starts, when the last part of the path may be the name of a method without its
/// <c>(</c>.
/// </param>
/// <param name="UnfinishedPrefixFrom">
/// Where the word <c>session</c> or <c>std</c>, or the name of a function, that ends it starts, when its <c>.</c> or its
/// <c>(</c> may be what is to follow.
/// </param>
internal sealed record CutShortEnd(
    int From,
    int OperandFrom,
    int? PathFrom,
    int? UnfinishedPrefixFrom = null
)
{
    /// <summary>What was written last, as a whole expression of a clause or of a value.</summary>
    public static CutShortEnd Of(Expression expression, int from)
    {
        var operandFrom = from;
        var operand = expression;

        while (operand is LogicalExpression logical)
        {
            operandFrom = logical.Location.TextSpan.End;
            operand = logical.Right;
        }

        var last = operand;

        while (last.Children.LastOrDefault() is { } child)
        {
            last = child;
        }

        // The alias, a member and the name that may be a method.
        var path = last is NameExpression { Segments.Count: > 2 } x ? x.Location : null;

        var unfinishedPrefix = last switch
        {
            NameExpression { Segments: [var single] } when StartsAnother(single.Text) =>
                last.Location,
            ParameterExpression parameter when StartsAnother(parameter.Name) => last.Location,
            _ => null,
        };

        return new CutShortEnd(
            from,
            operandFrom,
            path?.TextSpan.Start,
            unfinishedPrefix?.TextSpan.Start
        );
    }

    // 'session' and 'std' may be before a '.', and the name of a function before its '('.
    private static bool StartsAnother(string word) =>
        word is SessionExpression.Library or LanguageFunctions.Library
        || AggregateFunctions.IsName(word)
        || LanguageFunctions.Find(word) is not null;

    /// <summary>What was written last where only its <c>when</c> may be to follow: it is no operand of anything.</summary>
    public static CutShortEnd WhenMayFollow(int from) => new(from, int.MaxValue, null);
}
