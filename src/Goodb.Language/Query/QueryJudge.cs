using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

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
}

/// <summary>Holds each query of a file to its rules, against the entities of the whole project.</summary>
internal static class QueryJudge
{
    /// <param name="file">The queries of the file.</param>
    /// <param name="schemas">The schemas of every file, each entity declared once.</param>
    /// <param name="settings">The settings of the project.</param>
    /// <param name="cancellationToken">Looked at before each unit.</param>
    public static JudgedQueries Judge(
        QueryFile file,
        IEnumerable<SchemaModel> schemas,
        GeneratorConfig settings,
        CancellationToken cancellationToken = default
    )
    {
        var entities = new EntityCatalog(
            schemas,
            settings,
            settings.NamespaceOf(file.FilePath, file.ModuleName)
        );

        var diagnostics = new List<DiagnosticInfo>();
        var queries = new List<JudgedQuery>();
        var reachesLackingEntity = false;

        foreach (var query in file.Queries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var reachedBefore = entities.LackingEntitiesReached;
            var found = new List<DiagnosticInfo>();
            var judged = Judge(query, file, entities, settings, found);

            // The alias is reported where it is declared, and nothing that follows from it is (035).
            if (entities.LackingEntitiesReached > reachedBefore)
            {
                reachesLackingEntity = true;
                continue;
            }

            diagnostics.AddRange(found.Where(x => !query.Unfinished.Explains(x)));

            if (judged is not null)
            {
                queries.Add(judged);
            }
        }

        return new JudgedQueries(queries, diagnostics, reachesLackingEntity);
    }

    // The query with its plan, or null after reporting why there is none.
    private static JudgedQuery? Judge(
        QueryModel query,
        QueryFile file,
        EntityCatalog entities,
        GeneratorConfig settings,
        List<DiagnosticInfo> diagnostics
    )
    {
        // Its name is reported with the names of the other units; there is no method to write for it.
        if (!GeneratedName.IsIdentifier(Naming.ToPascalCase(query.Name)))
        {
            return null;
        }

        if (entities.Find(query.RootEntity, file.ModuleName) is not { } root)
        {
            diagnostics.Add(
                entities.Unresolved(
                    query.Name,
                    query.RootEntity,
                    query.Body.SourceSegments[0].Location
                )
            );

            return null;
        }

        var context = new PlanningContext(
            query,
            file.ModuleName,
            file.FilePath,
            root,
            entities,
            settings.Naming,
            diagnostics
        );

        var plan = new QueryPlanner(context).Plan();

        return plan is null ? null : new JudgedQuery(query, root, plan);
    }
}
