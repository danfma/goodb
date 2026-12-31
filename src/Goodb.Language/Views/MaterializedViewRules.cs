using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Views;

/// <summary>What a view that keeps its rows may not read, and what its <c>rules</c> may not hold (099).</summary>
internal static class MaterializedViewRules
{
    /// <param name="view">The view, with its members.</param>
    /// <param name="project">The entities, with their policies.</param>
    public static IReadOnlyList<DiagnosticInfo> Problems(
        ResolvedView view,
        ProjectEntities project
    ) => view.IsMaterialized ? [.. PoliciesUnder(view, project), .. Clock(view)] : [];

    /// <summary>What is wrong with its rules, without which there are no indexes to make.</summary>
    public static IReadOnlyList<DiagnosticInfo> ProblemsOfRules(
        EntityModel view,
        ProjectEntities project
    )
    {
        var calls = CallsInIndexes(view).ToList();

        return calls.Count > 0
            ? calls
            :
            [
                .. IndexRules.Problems(
                    view,
                    project.Targets,
                    project.Settings.Naming,
                    project.Settings.Database
                ),
                .. OptionalMembersOfKey(view),
            ];
    }

    /// <summary>Whether the query of a view reads the time itself.</summary>
    public static bool ReadsClock(QueryModel query) => ClockOf(query) is not null;

    // PostgreSQL has no row security of a materialized view, which keeps what its owner read. The first one is enough
    // to say: the annotation goes, whatever the others are.
    private static IEnumerable<DiagnosticInfo> PoliciesUnder(
        ResolvedView view,
        ProjectEntities project
    ) =>
        project
            .Policed.Where(x => view.Reaches(x.Name))
            .SelectMany(x => project.EntitiesOf([x.Name]))
            .OrderBy(x => x, System.StringComparer.Ordinal)
            .Take(1)
            .Select(x =>
                ViewRules.Problem(
                    view.Model.NameLocation,
                    $"'{view.Model.Name}' is materialized and reads '{x}', which has a policy: a materialized view has no row security and would show the rows of every tenant; remove '@materialized'"
                )
            );

    private static IEnumerable<DiagnosticInfo> Clock(ResolvedView view) =>
        view.ReadsClock
            ?
            [
                ViewRules.Problem(
                    ClockOf(view.Model.View!.Query!)?.Location ?? view.Model.NameLocation,
                    $"'{view.Model.Name}' is materialized and reads '{NativeFunction.Now.Call}', which would stand still until the next 'refresh'; compare with it in the query that reads the view"
                ),
            ]
            : [];

    private static FunctionExpression? ClockOf(QueryModel query) =>
        query
            .Body.Expressions.OfType<FunctionExpression>()
            .FirstOrDefault(x =>
                x.Library == NativeFunction.Now.Library && x.Name == NativeFunction.Now.Name
            );

    // The migrations follow the functions that the tables (101) and the query of a view call, and not those of its rules.
    private static IEnumerable<DiagnosticInfo> CallsInIndexes(EntityModel view) =>
        view
            .Indexes.SelectMany(x => x.Members)
            .Where(x => x.Call is not null)
            .Select(x =>
                ViewRules.Problem(
                    x.Location,
                    $"The 'rules' of '{view.Name}' call '{x.Name}', and those of a materialized view name its members alone; give the call a name in its 'select', and index that member"
                )
            );

    // An index holds two rows without the member, and a key does not.
    private static IEnumerable<DiagnosticInfo> OptionalMembersOfKey(EntityModel view) =>
        view
            .Indexes.Where(x => x.IsPrimary)
            .SelectMany(x => x.Members)
            .Where(x => IsOptional(view, PartName.MemberOf(x.Name)))
            .Select(x =>
                ViewRules.Problem(
                    x.Location,
                    $"The 'primary' of '{view.Name}' names '{x.Name}', which may be missing; write 'unique'"
                )
            );

    private static bool IsOptional(EntityModel view, string member) =>
        view.Properties.Any(x => x.Name == member && x.IsNullable)
        || view.References.Any(x => x.Name == member && !x.IsRequired);
}
