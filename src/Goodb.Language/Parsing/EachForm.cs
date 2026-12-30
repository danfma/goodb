using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The short form of an aggregate of one member (087): <c>sum(c.orders.each.total)</c> is read as
/// <c>sum(from each in c.orders select each.total)</c>, so that one plan serves both. <c>each</c> stays free as a name.
/// </summary>
internal static class EachForm
{
    /// <summary>What stands between the collection and the member of its items.</summary>
    public const string Word = "each";

    // The collection, 'each' and the member.
    private const int FewestSegments = 3;

    /// <summary>Whether <paramref name="kind"/> takes the short form.</summary>
    public static bool IsTakenBy(AggregateKind kind) =>
        kind
            is AggregateKind.Sum
                or AggregateKind.Average
                or AggregateKind.Min
                or AggregateKind.Max;

    /// <summary>
    /// The query that <paramref name="path"/> stands for, or <see langword="null"/> where it is none. The schema may
    /// still say that <c>each</c> is a member there, which the planner asks.
    /// </summary>
    public static SubqueryExpression? QueryOf(
        NameExpression path,
        NamesInScope? names,
        ICollection<string> parameterNames
    )
    {
        var segments = path.Segments;

        if (segments.Count < FewestSegments || segments[segments.Count - 2].Text != Word)
        {
            return null;
        }

        var source = new EquatableArray<NameSegment>([.. segments.Take(segments.Count - 2)]);
        var root = source[0].Text;
        var isNamedAlone = source.Count == 1;

        // A row is no collection, so what follows its name is a member of it.
        if (isNamedAlone && names?.IsRow(root) == true)
        {
            return null;
        }

        var each = segments[segments.Count - 2];
        var alias = FreeAlias(names, parameterNames);
        var isGroup = isNamedAlone && names?.IsGroup(root) == true;

        var value = new NameExpression(
            new EquatableArray<NameSegment>([
                new NameSegment(alias, each.Location),
                segments[segments.Count - 1],
            ]),
            segments[segments.Count - 1].Location
        );

        var query = new QueryBlockModel(
            alias,
            string.Join(".", source.Select(x => x.Text)),
            source,
            new EquatableArray<QueryClause>([]),
            new SelectModel(new EquatableArray<SelectedMember>([]), Value: value),
            each.Location
        )
        {
            IsGroupSource = isGroup,
            IsLetSource = isNamedAlone && !isGroup && names?.IsLet(root) == true,
        };

        return new SubqueryExpression(query, path.Location) { IsOfAggregate = true };
    }

    // A name of the unit may be 'each', and the row of the query hides none.
    private static string FreeAlias(NamesInScope? names, ICollection<string> parameterNames)
    {
        var alias = Word;

        for (var i = 2; names?.Find(alias) is not null || parameterNames.Contains(alias); i++)
        {
            alias = Word + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return alias;
    }
}
