using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Views;

/// <summary>What a query may have and a view may not (099), as far as its text says it (<c>ORM688</c>).</summary>
internal static class ViewRules
{
    public static IEnumerable<DiagnosticInfo> Problems(QueryModel view) =>
        SessionValues(view)
            .Concat(UnkeptOrder(view))
            .Concat(Lock(view))
            .Concat(Targets(view))
            .Concat(MembersThatAreNoColumn(view));

    /// <summary>
    /// The calls of functions that are written in GoodbQL (103), as <c>ORM374</c>: a view is kept as it is written, and
    /// the body of one is not there.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> CallsOfWritten(
        QueryModel view,
        string module,
        WrittenFunctions functions
    ) =>
        view
            .Body.Expressions.OfType<FunctionExpression>()
            .Where(x =>
                x.IsOfTheDatabase && functions.Find(x.Library ?? module, x.Name) is not null
            )
            .GroupBy(x => x.Location)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.FunctionNotCalledHere,
                x.Key,
                new EquatableArray<string>([
                    x.First().Written,
                    $"view '{view.Name}'",
                    ReasonsOfNoCall.ViewKeepsNoBody,
                ])
            ));

    /// <summary>The computed members that it reads (106), which are bodies as well.</summary>
    public static IEnumerable<DiagnosticInfo> ReadsOfMembers(
        QueryModel view,
        IReadOnlyList<ReadMember> members
    ) =>
        members
            .GroupBy(x => x.Location)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.FunctionNotCalledHere,
                x.Key,
                new EquatableArray<string>([
                    x.First().Member.Function.Name,
                    $"view '{view.Name}'",
                    ReasonsOfNoCall.ViewKeepsNoBody,
                ])
            ));

    public static DiagnosticInfo ReadsItself(ViewCycle cycle)
    {
        var name = cycle.View.Model.Name;

        var through =
            cycle.Through.Count > 0
                ? $", through {string.Join(", ", cycle.Through.Select(x => x.Model.Name))}"
                : string.Empty;

        return Problem(cycle.View.Model.NameLocation, $"View '{name}' reads itself{through}");
    }

    public static DiagnosticInfo IsNoColumn(string view, string member, LocationInfo? location) =>
        Problem(
            location,
            $"View '{view}' has '{member}', which is no column: select its members, each with a name"
        );

    private static IEnumerable<DiagnosticInfo> SessionValues(QueryModel view) =>
        view
            .Body.Expressions.OfType<SessionExpression>()
            .GroupBy(x => x.Location)
            .Select(x =>
                Problem(
                    x.Key,
                    $"View '{view.Name}' reads '{SessionExpression.Prefix}{x.First().Name}', and a view takes no value of the session; a policy of what it reads holds through it, or compare it in the query that reads the view"
                )
            );

    // The rows of a view have no order, so one that decides nothing would be taken for one that does.
    private static IEnumerable<DiagnosticInfo> UnkeptOrder(QueryModel view) =>
        view.Body.IsList
            ? view.Body.SourceQueries.SelectMany(x => UnkeptOrder(view.Name, x.Query))
            : UnkeptOrder(view.Name, view.Body);

    private static IEnumerable<DiagnosticInfo> UnkeptOrder(string view, QueryBlockModel body)
    {
        var clauses = body.Clauses.ToList();
        var last = clauses.FindLastIndex(x => x is OrderClause);

        if (last < 0 || clauses.Skip(last).Any(x => x is TakeClause or PickClause))
        {
            yield break;
        }

        var order = (OrderClause)clauses[last];

        yield return Problem(
            order.Terms[0].Key.Location,
            $"View '{view}' has an 'order by' that nothing keeps: order the query that reads the view, or write 'take' or 'pick' after it"
        );
    }

    private static IEnumerable<DiagnosticInfo> Lock(QueryModel view) =>
        view.Body.Locks is { Count: > 0 } locks
            ?
            [
                Problem(
                    locks[0].Location,
                    $"View '{view.Name}' locks rows, which only a query does: lock the rows of the entities in the query that needs them"
                ),
            ]
            : [];

    private static IEnumerable<DiagnosticInfo> Targets(QueryModel view) =>
        view.Body.Select.Targets.Select(x =>
            Problem(
                x.Location,
                $"View '{view.Name}' has an 'into', and its type is the one that is generated for it; write 'into' in the query that reads the view"
            )
        );

    private static IEnumerable<DiagnosticInfo> MembersThatAreNoColumn(QueryModel view)
    {
        var select = view.Body.Select;

        // The queries of a list (128) name their members, or are refused where they are planned.
        if (view.Body.IsList)
        {
            return [];
        }

        if (select is { Projection.Count: 0, Shape: null, Composition: null })
        {
            return [IsNoColumn(view.Name, view.Alias, view.NameLocation)];
        }

        var nested = (select.Shape?.Nodes ?? new([])).Where(x => x.IsRef || x.IsSingleMember);
        var items = (select.Composition?.Members ?? new([])).Where(x => x.Shape is not null);

        return nested
            .Select(x => IsNoColumn(view.Name, x.Name, x.Location))
            .Concat(items.Select(x => IsNoColumn(view.Name, x.Name, x.Location)));
    }

    public static DiagnosticInfo Problem(LocationInfo? location, string message) =>
        new(DiagnosticDescriptors.InvalidView, location, new EquatableArray<string>([message]));
}
