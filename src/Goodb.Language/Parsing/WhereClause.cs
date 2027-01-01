using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>One <c>where</c>, with the parameters whose presence makes it part of the command (016 FR-012).</summary>
/// <param name="Condition">What the clause asks of a row.</param>
/// <param name="When">The parameters of <c>when</c>; empty when the clause always applies.</param>
/// <param name="ConditionText">The condition as written, on one line save for a text of several, for diagnostics.</param>
internal sealed record WhereClause(
    Expression Condition,
    EquatableArray<ParameterExpression> When,
    string ConditionText
) : QueryClause
{
    /// <summary>
    /// The <c>or where</c> that follow it, each with its own <c>when</c> (102): a row passes when it meets one of those that
    /// are part of the command, and every row does when none is.
    /// </summary>
    public EquatableArray<WhereClause> Alternatives { get; init; } = new([]);

    public override IEnumerable<Expression> Expressions =>
        [Condition, .. Alternatives.SelectMany(x => x.Expressions)];

    public override IEnumerable<Expression> ExpressionsWithoutWhen => [];
}
