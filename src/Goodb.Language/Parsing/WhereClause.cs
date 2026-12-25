using System.Collections.Generic;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>One <c>where</c>, with the parameters whose presence makes it part of the command (016 FR-012).</summary>
/// <param name="Condition">What the clause asks of a row.</param>
/// <param name="When">The parameters of <c>when</c>; empty when the clause always applies.</param>
/// <param name="ConditionText">The condition as written, on one line, for diagnostics.</param>
internal sealed record WhereClause(
    Expression Condition,
    EquatableArray<ParameterExpression> When,
    string ConditionText
) : QueryClause
{
    public override IEnumerable<Expression> Expressions => [Condition];
}
