using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Units;

namespace Goodb.SourceGeneration.Query;

/// <summary>A query that passed its rules, with what a generator writes of it.</summary>
/// <param name="Query">The query.</param>
/// <param name="Root">The entity it selects from.</param>
/// <param name="Plan">What its method runs and reads.</param>
internal sealed record JudgedQuery(QueryModel Query, CatalogEntity Root, PlannedQuery Plan);

/// <summary>What the rules say of the queries of one file.</summary>
/// <param name="Queries">Those that passed, in the order declared.</param>
/// <param name="Diagnostics">What is wrong with the others.</param>
/// <param name="ReachesLackingEntity">
/// Whether a query reaches an entity that lacks members (035); it has no plan here and nothing is said of it.
/// </param>
internal sealed record JudgedQueries(
    IReadOnlyList<JudgedQuery> Queries,
    IReadOnlyList<DiagnosticInfo> Diagnostics,
    bool ReachesLackingEntity
)
{
    public static JudgedQueries Nothing { get; } = new([], [], ReachesLackingEntity: false);

    /// <summary>The queries without <c>from</c> that passed (042).</summary>
    public IReadOnlyList<JudgedCallQuery> Calls { get; init; } = [];
}

/// <summary>A query without <c>from</c> that passed its rules.</summary>
internal sealed record JudgedCallQuery(QueryModel Query, PlannedCallQuery Plan);

/// <summary>Holds each query of a file to its rules, against the entities of the whole project.</summary>
internal static class QueryJudge
{
    /// <param name="file">The queries of the file.</param>
    /// <param name="project">The entities of the project.</param>
    /// <param name="cancellationToken">Looked at before each unit.</param>
    public static JudgedQueries Judge(
        QueryFile file,
        ProjectEntities project,
        CancellationToken cancellationToken = default
    ) => Judge(file, project, names: null, cancellationToken);

    /// <summary>
    /// As the other overload, and tells <paramref name="names"/> what the names of the units name, as far as they are
    /// resolved.
    /// </summary>
    public static JudgedQueries Judge(
        QueryFile file,
        ProjectEntities project,
        NameIndex? names,
        CancellationToken cancellationToken
    )
    {
        var settings = project.Settings;

        var entities = new EntityCatalog(
            project,
            settings.NamespaceOf(file.FilePath, file.ModuleName)
        );

        var verdicts = UnitJudging.Judge(
            file.Queries.Where(x => !x.SelectsCalls),
            file.ModuleName,
            entities,
            x => new UnitSubject(
                x.Name,
                x.RootEntity,
                x.Body.SourceSegments[0].Location,
                x.Unfinished,
                IsWhole: true
            ),
            (query, root, diagnostics) =>
                Plan(query, root, file, entities, settings, diagnostics, names),
            cancellationToken
        );

        var calls = JudgeCalls(file, entities, settings.Naming, names, cancellationToken);

        return new JudgedQueries(
            verdicts.Passed,
            [.. verdicts.Diagnostics, .. calls.Diagnostics],
            verdicts.ReachesLackingEntity || calls.ReachesLackingEntity
        )
        {
            Calls = calls.Passed,
        };
    }

    // Those have no entity, so nothing of one is held against them.
    private static UnitVerdicts<JudgedCallQuery> JudgeCalls(
        QueryFile file,
        EntityCatalog entities,
        NamingConvention convention,
        NameIndex? names,
        CancellationToken cancellationToken
    ) =>
        UnitJudging.JudgeEach<QueryModel, JudgedCallQuery>(
            file.Queries.Where(x => x.SelectsCalls),
            entities,
            x => new UnitSubject(
                x.Name,
                string.Empty,
                x.NameLocation!,
                x.Unfinished,
                IsWhole: true
            ),
            (query, found) => PlanCalls(query, file, entities, convention, found, names),
            cancellationToken
        );

    // As Plan, for a query without an entity.
    private static JudgedCallQuery? PlanCalls(
        QueryModel query,
        QueryFile file,
        EntityCatalog entities,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics,
        NameIndex? names
    )
    {
        if (Typed(query, file, entities, diagnostics) is not { } typed)
        {
            return null;
        }

        var plan = new CallQueryPlanner(
            typed,
            file.ModuleName,
            entities,
            convention,
            diagnostics
        ).Plan();

        if (plan is null)
        {
            return null;
        }

        if (query.NameLocation is { } declared && names?.Wants(declared.FilePath) == true)
        {
            names.Describe(declared, UnitSignature.Of(typed, plan));
        }

        return new JudgedCallQuery(typed, plan);
    }

    // The query with the types of its parameters, or null after reporting one that has none.
    private static QueryModel? Typed(
        QueryModel query,
        QueryFile file,
        EntityCatalog entities,
        List<DiagnosticInfo> diagnostics
    ) =>
        KeyParameters.Typed(query.Parameters, file.ModuleName, entities, diagnostics)
            is { } parameters
            ? query with
            {
                Parameters = parameters,
            }
            : null;

    // The query with its plan, or null after reporting why there is none.
    private static JudgedQuery? Plan(
        QueryModel query,
        CatalogEntity root,
        QueryFile file,
        EntityCatalog entities,
        ProjectSettings settings,
        List<DiagnosticInfo> diagnostics,
        NameIndex? names
    )
    {
        if (Typed(query, file, entities, diagnostics) is not { } typed)
        {
            return null;
        }

        var context = new PlanningContext(
            typed,
            file.ModuleName,
            file.FilePath,
            root,
            entities,
            settings.Naming,
            diagnostics
        )
        {
            RunsOnSqliteAlone = settings.RunsOnSqliteAlone,
            Names = names,
        };

        var plan = new QueryPlanner(context).Plan();

        if (plan is null)
        {
            return null;
        }

        if (query.NameLocation is { } declared && names?.Wants(declared.FilePath) == true)
        {
            names.Describe(declared, UnitSignature.Of(typed, plan, root));
        }

        return new JudgedQuery(typed, root, plan);
    }
}
