using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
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
    /// Whether what a rule says of the unit only follows from what is not finished, so that it is not said.
    /// </summary>
    public bool Explains(DiagnosticInfo diagnostic) =>
        (Parameters && FollowsFromAParameterLeftOut(diagnostic.Descriptor))
        || (End?.Explains(diagnostic) ?? false);

    // A name that the list did not give is no parameter, and may be the name of a member.
    private static bool FollowsFromAParameterLeftOut(DiagnosticDescriptor rule) =>
        rule == DiagnosticDescriptors.UnknownName
        || rule == DiagnosticDescriptors.UnqualifiedMember
        || rule == DiagnosticDescriptors.InvalidGuard;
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
internal sealed record CutShortEnd(int From, int OperandFrom, int? PathFrom)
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

        return new CutShortEnd(from, operandFrom, path?.TextSpan.Start);
    }

    public bool Explains(DiagnosticInfo diagnostic)
    {
        var rule = diagnostic.Descriptor;
        var at = diagnostic.Location?.TextSpan.Start;

        // 'when' may follow the whole of it.
        if (rule == DiagnosticDescriptors.OptionalWithoutGuard)
        {
            return at >= From;
        }

        // A value alone may be one side of a comparison, and a collection may be what a method is called on.
        if (
            rule == DiagnosticDescriptors.InvalidOperand
            || rule == DiagnosticDescriptors.ConditionWithoutMember
            || rule == DiagnosticDescriptors.InvalidCollectionUse
        )
        {
            return at >= OperandFrom;
        }

        return rule == DiagnosticDescriptors.UnknownQueryColumn && at >= PathFrom;
    }
}
