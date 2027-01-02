using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Why a query cannot lock its rows (<c>ORM491</c>), as far as its clauses alone say it (059). The planner reports it, and
/// the completion offers no lock where there is one.
/// </summary>
internal static class RowLockRefusals
{
    public static IEnumerable<string> Of(IReadOnlyCollection<QueryClause> clauses)
    {
        if (clauses.Any(x => x is GroupClause))
        {
            yield return "it groups rows with 'group'";
        }

        if (clauses.Any(x => x is PickClause))
        {
            yield return "it chooses rows of each key with 'pick'";
        }

        // PostgreSQL locks the rows that OFFSET passes over, which are none of the page.
        if (clauses.Any(x => x is SkipClause))
        {
            yield return "PostgreSQL also locks the rows that 'skip' passes over";
        }

        if (clauses.SkipWhile(x => !IsOfPage(x)).Any(x => !IsOfPage(x) && x is not PickClause))
        {
            yield return "its rows are filtered, joined or ordered after a page";
        }
    }

    /// <summary>
    /// Whether it is an <c>any</c> or an <c>all</c> of a <c>where</c>, which is an <c>EXISTS</c> and leaves the rows of the
    /// query those of its tables.
    /// </summary>
    public static bool AsksOtherRows(
        AggregateCallExpression call,
        IReadOnlyCollection<QueryClause> clauses
    ) => call.Kind is AggregateKind.Any or AggregateKind.All && IsOfWhere(call, clauses);

    public static bool IsOfWhere(
        AggregateCallExpression call,
        IReadOnlyCollection<QueryClause> clauses
    ) =>
        clauses
            .OfType<WhereClause>()
            .SelectMany(x => x.Expressions)
            .SelectMany(x => x.DescendantsAndSelf())
            .Any(x => ReferenceEquals(x, call));

    private static bool IsOfPage(QueryClause clause) => clause is SkipClause or TakeClause;
}
