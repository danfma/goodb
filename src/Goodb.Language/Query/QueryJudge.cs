using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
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
                Plan(query, root, file, entities, settings.Naming, diagnostics),
            cancellationToken
        );

        var diagnostics = new List<DiagnosticInfo>(verdicts.Diagnostics);
        var calls = JudgeCalls(file, entities, settings.Naming, diagnostics, cancellationToken);

        return new JudgedQueries(verdicts.Passed, diagnostics, verdicts.ReachesLackingEntity)
        {
            Calls = calls,
        };
    }

    // Those have no entity, so nothing of one is held against them.
    private static List<JudgedCallQuery> JudgeCalls(
        QueryFile file,
        EntityCatalog entities,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics,
        CancellationToken cancellationToken
    )
    {
        var passed = new List<JudgedCallQuery>();

        foreach (var query in file.Queries.Where(x => x.SelectsCalls))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!GeneratedName.IsIdentifier(Naming.ToPascalCase(query.Name)))
            {
                continue;
            }

            var found = new List<DiagnosticInfo>();

            var plan = new CallQueryPlanner(
                query,
                file.ModuleName,
                entities,
                convention,
                found
            ).Plan();

            diagnostics.AddRange(found.Where(x => !query.Unfinished.Explains(x)));

            if (plan is not null && query.Unfinished.IsNothing)
            {
                passed.Add(new JudgedCallQuery(query, plan));
            }
        }

        return passed;
    }

    // The query with its plan, or null after reporting why there is none.
    private static JudgedQuery? Plan(
        QueryModel query,
        CatalogEntity root,
        QueryFile file,
        EntityCatalog entities,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics
    )
    {
        var context = new PlanningContext(
            query,
            file.ModuleName,
            file.FilePath,
            root,
            entities,
            convention,
            diagnostics
        );

        var plan = new QueryPlanner(context).Plan();

        return plan is null ? null : new JudgedQuery(query, root, plan);
    }
}
