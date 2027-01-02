using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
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
/// <param name="Queries">Those that passed: the ones over an entity, then the ones over several queries (098).</param>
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

    /// <summary>The queries without <c>from</c> that passed (042, 056).</summary>
    public IReadOnlyList<JudgedRowlessQuery> Rowless { get; init; } = [];

    /// <summary>
    /// Those over entities that name a type which is not generated: they have no method, but a view of them still has its
    /// members (099).
    /// </summary>
    public IReadOnlyList<JudgedQuery> OfWithheldTypes { get; init; } = [];
}

/// <summary>A query without <c>from</c> that passed its rules.</summary>
internal sealed record JudgedRowlessQuery(QueryModel Query, PlannedQuery Plan);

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
            file.Queries.Where(x => !x.WithoutFrom && !x.Body.ReadsQueries),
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

        var combined = UnitJudging.JudgeEach<QueryModel, JudgedQuery>(
            file.Queries.Where(x => x.Body.ReadsQueries),
            entities,
            SubjectWithoutEntity,
            (query, found) => PlanCombined(query, file, entities, settings, found, names),
            cancellationToken
        );

        var rowless = JudgeRowless(file, entities, settings, names, cancellationToken);

        return new JudgedQueries(
            [.. verdicts.Passed, .. combined.Passed],
            [.. verdicts.Diagnostics, .. combined.Diagnostics, .. rowless.Diagnostics],
            verdicts.ReachesLackingEntity
                || combined.ReachesLackingEntity
                || rowless.ReachesLackingEntity
        )
        {
            Rowless = rowless.Passed,
            OfWithheldTypes = [.. verdicts.OfWithheldTypes, .. combined.OfWithheldTypes],
        };
    }

    // Those have no entity, so nothing of one is held against them.
    private static UnitVerdicts<JudgedRowlessQuery> JudgeRowless(
        QueryFile file,
        EntityCatalog entities,
        ProjectSettings settings,
        NameIndex? names,
        CancellationToken cancellationToken
    ) =>
        UnitJudging.JudgeEach<QueryModel, JudgedRowlessQuery>(
            file.Queries.Where(x => x.WithoutFrom),
            entities,
            SubjectWithoutEntity,
            (query, found) => PlanRowless(query, file, entities, settings, found, names),
            cancellationToken
        );

    private static UnitSubject SubjectWithoutEntity(QueryModel query) =>
        new(query.Name, string.Empty, query.NameLocation!, query.Unfinished, IsWhole: true);

    // A row of several queries (098) is known once they are planned, and the query around them is planned over that row:
    // they are planned once for what the row is, which says all that is wrong with them, and again in the statement.
    private static JudgedQuery? PlanCombined(
        QueryModel query,
        QueryFile file,
        EntityCatalog entities,
        ProjectSettings settings,
        List<DiagnosticInfo> diagnostics,
        NameIndex? names
    )
    {
        var found = new List<DiagnosticInfo>();

        if (Typed(query, file, entities, found) is not { } typed)
        {
            diagnostics.AddRange(found);

            return null;
        }

        var ofTheSource = UnitPlanning.Plan(
            found,
            (called, told) =>
                new QueryPlanner(
                    ContextOf(
                        typed,
                        RowlessQueryPlanner.EmptyRoot(file.ModuleName),
                        file,
                        entities,
                        settings,
                        names,
                        told,
                        called
                    )
                ).RowOfTheSource()
        );

        if (ofTheSource is not { } row)
        {
            diagnostics.AddRange(found);

            return null;
        }

        var named = typed with { Body = CombinedRow.WithItsMembers(typed.Body, row.Model) };

        // The members of a view that is a list (128) are known only here, and each is a column of its own, as a shape has them.
        var whole = typed.IsOfAView ? ShapePlanner.AsShape(named) : named;

        return Plan(whole, row, file, entities, settings, diagnostics, names);
    }

    // As Plan, for a query without an entity.
    private static JudgedRowlessQuery? PlanRowless(
        QueryModel query,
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

        var plan = UnitPlanning.Plan(
            diagnostics,
            (called, told) =>
                new RowlessQueryPlanner(
                    ContextOf(
                        typed,
                        RowlessQueryPlanner.EmptyRoot(file.ModuleName),
                        file,
                        entities,
                        settings,
                        names,
                        told,
                        called
                    )
                ).Plan()
        );

        if (plan is null)
        {
            return null;
        }

        if (query.NameLocation is { } declared && names?.Describes(declared.FilePath) == true)
        {
            names.Describe(declared, UnitSignature.Of(typed, plan, root: null));
        }

        return new JudgedRowlessQuery(typed, plan);
    }

    private static PlanningContext ContextOf(
        QueryModel typed,
        CatalogEntity root,
        QueryFile file,
        EntityCatalog entities,
        ProjectSettings settings,
        NameIndex? names,
        List<DiagnosticInfo> diagnostics,
        CalledFunctions called
    ) =>
        new(
            typed,
            file.ModuleName,
            file.FilePath,
            root,
            entities,
            settings.Naming,
            diagnostics,
            called
        )
        {
            RunsOnSqliteAlone = settings.RunsOnSqliteAlone,
            Names = names,
        };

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
        if (Typed(query, file, entities, diagnostics) is not { } written)
        {
            return null;
        }

        var typed = ComputedSelection.Of(written, root, entities.Functions.Written.RowMembers);

        var plan = UnitPlanning.Plan(
            diagnostics,
            (called, told) =>
                new QueryPlanner(
                    ContextOf(typed, root, file, entities, settings, names, told, called)
                ).Plan()
        );

        if (plan is null)
        {
            return null;
        }

        if (
            query is { NameLocation: { } declared, IsOfAView: false }
            && names?.Describes(declared.FilePath) == true
        )
        {
            names.Describe(declared, UnitSignature.Of(typed, plan, root));
        }

        return new JudgedQuery(typed, root, plan);
    }
}
