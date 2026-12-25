using System.Collections.Generic;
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
internal sealed record JudgedQueries(
    IReadOnlyList<JudgedQuery> Queries,
    IReadOnlyList<DiagnosticInfo> Diagnostics
)
{
    public static JudgedQueries Nothing { get; } = new([], []);
}

/// <summary>Holds each query of a file to its rules, against the entities of the whole project.</summary>
internal static class QueryJudge
{
    /// <param name="file">The queries of the file.</param>
    /// <param name="schemas">The schemas of every file, each entity declared once.</param>
    /// <param name="settings">The settings of the project.</param>
    public static JudgedQueries Judge(
        QueryFile file,
        IEnumerable<SchemaModel> schemas,
        GeneratorConfig settings
    )
    {
        var entities = new EntityCatalog(
            schemas,
            settings,
            settings.NamespaceOf(file.FilePath, file.ModuleName)
        );

        var diagnostics = new List<DiagnosticInfo>();
        var queries = new List<JudgedQuery>();

        foreach (var query in file.Queries)
        {
            // Its name is reported with the names of the other units; there is no method to write for it.
            if (!GeneratedName.IsIdentifier(Naming.ToPascalCase(query.Name)))
            {
                continue;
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

                continue;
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

            if (new QueryPlanner(context).Plan() is { } plan)
            {
                queries.Add(new JudgedQuery(query, root, plan));
            }
        }

        // The alias is reported where it is declared, and nothing that follows from it is (035).
        return entities.ReachedLackingEntity
            ? JudgedQueries.Nothing
            : new JudgedQueries(queries, diagnostics);
    }
}
