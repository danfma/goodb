using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// What may be a key that tells rows apart, in <c>group … by</c> (087) and in <c>pick … per</c> (094), reported as
/// <paramref name="refusal"/>.
/// </summary>
internal sealed class KeyOperands(
    UnitScope scope,
    PlanningContext context,
    DiagnosticDescriptor refusal
)
{
    /// <summary>Whether <paramref name="value"/> may tell rows apart; it is reported where it may not.</summary>
    public bool IsValid(
        Expression value,
        LocationInfo location,
        string clause,
        string subject,
        System.Func<string, string> wholeRowAdvice
    )
    {
        WhereClauses.RefuseOptional(value, clause, scope, context.Query.DeclaredParameters);

        if (scope.IsCollection(value) || scope.IsValueCollection(value))
        {
            scope.Report(refusal, location, $"{subject} cannot be a collection");

            return false;
        }

        if (
            value
                .DescendantsAndSelf()
                .Any(x =>
                    x is SubqueryExpression
                    || (x is AggregateCallExpression call && scope.IsRowAggregate(call))
                )
        )
        {
            scope.Report(refusal, location, $"{subject} cannot be a subquery or aggregate");

            return false;
        }

        if (
            value.Unwrapped is NameExpression { Segments.Count: 1 } single
            && scope.Row(single.Segments[0].Text) is not null
        )
        {
            var alias = single.Segments[0].Text;

            scope.Report(
                refusal,
                location,
                $"{subject} cannot be the whole row '{alias}'; {wholeRowAdvice(alias)}"
            );

            return false;
        }

        return true;
    }
}
