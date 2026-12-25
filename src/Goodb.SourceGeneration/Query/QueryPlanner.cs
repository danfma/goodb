using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>What the generated method of a query runs and reads.</summary>
/// <param name="Statement">The SELECT.</param>
/// <param name="Binds">The values it binds, in the order of its parameter numbers.</param>
/// <param name="Shape">The plan of a shaped or composed result, or null.</param>
/// <param name="NonNegative">The caller's values that must not be negative.</param>
internal sealed record PlannedQuery(
    SqlStatement Statement,
    IReadOnlyList<SqlBind> Binds,
    ShapePlan? Shape,
    IReadOnlyList<QueryParameter> NonNegative
);

/// <summary>Checks a query against the schema and builds its SELECT in the same pass.</summary>
internal sealed class QueryPlanner(PlanningContext context)
{
    private readonly QueryModel query = context.Query;

    private readonly CatalogEntity root = context.Root;

    /// <summary>Returns the plan, or <see langword="null"/> after reporting why the query cannot be generated.</summary>
    public PlannedQuery? Plan()
    {
        var errorsBefore = context.Errors;
        var isResultValid = CheckResult();

        var scope = new UnitScope(
            new UnitContext(
                query.Name,
                query.Alias,
                root,
                query.Parameters,
                context.Entities,
                context.Convention
            )
            {
                QualifiesRoot = query.IsRelational,
            },
            context.Diagnostics
        );

        var collections = new CollectionPlanner(scope, context);
        scope.Collections = collections;

        var clauses = query.Body.Clauses.ToList();
        var stages = new QueryStages();
        var planner = new ClausePlanner(
            scope,
            context,
            stages,
            LetUses.Of(clauses, query.Body.Select.Expressions)
        );

        // The values of the result are bound before those of the keys and the page that end the query.
        var last = clauses.FindLastIndex(x => x is WhereClause or LetClause or JoinClause);
        planner.Read(clauses.Take(last + 1));

        var children = collections.Count;
        var shape = isResultValid ? Records(scope) : null;
        var readsChildren = collections.Count > children || ComputesChildren(stages);

        planner.Read(clauses.Skip(last + 1));

        if (context.Errors > errorsBefore)
        {
            return null;
        }

        var statement = Select(shape, stages, readsChildren);
        CheckKeysOfDistinct(statement);

        return context.Errors > errorsBefore
            ? null
            : new PlannedQuery(statement, scope.Binds, shape, context.NonNegative);
    }

    private ShapePlan? Records(UnitScope scope)
    {
        var planner = new ShapePlanner(scope, context);

        return query.IsShaped ? planner.Shape(ResultType(), query, root)
            : query.IsComposed ? planner.Composition(ResultType(), query)
            : null;
    }

    private static bool ComputesChildren(QueryStages stages) =>
        stages.Current.Steps.OfType<ComputeJoin>().Any(x => x.Value is not ColumnExpr);

    // The names of the select list; expressions are checked while they are translated.
    private bool CheckResult()
    {
        var entity = root.Model;

        foreach (var field in query.ProjectionFields)
        {
            if (entity.Properties.All(x => x.Name != field.Name))
            {
                context.Report(DiagnosticDescriptors.UnknownQueryColumn, field.Name, entity.Name);
            }
        }

        if (query.IntoType is not null && !query.IsComposed)
        {
            context.Report(DiagnosticDescriptors.IntoWithoutComposition);
        }

        var isValid =
            !query.IsShaped
            || new ShapeValidator(
                query.Name,
                context.FilePath,
                context.Entities,
                context.Diagnostics
            ).Validate(query.Shape!.Nodes, root, ResultType());

        context.Diagnostics.AddRange(ResultMemberProblems());

        return isValid;
    }

    private string ResultType() =>
        GroupName.ResultTypeName(query.Group, Naming.ToPascalCase(query.Name));

    // The members of the record a composition or a projection returns; ShapeValidator has those of a shape.
    private IEnumerable<DiagnosticInfo> ResultMemberProblems()
    {
        var type = new GeneratedType(ResultType(), $"a result member of query '{query.Name}'");

        if (!query.IsComposed)
        {
            return GeneratedName.Check(
                type,
                query.ProjectionFields.Select(x => SelectedMembers.Declared(x, "the query")),
                areEntityMembers: true
            );
        }

        return GeneratedName.Check(
            type,
            query.Composition!.Members.Select(x => new DeclaredMember(
                x.Name,
                Naming.ToPascalCase(x.Name),
                x.Location,
                "write another name before '='"
            ))
        );
    }

    private SelectBlock Select(ShapePlan? shape, QueryStages stages, bool readsChildren)
    {
        var entity = root.Model;
        var alias = query.IsRelational ? query.Alias : null;

        var table = new TableSource(
            EntityTables.Of(entity, root.DefaultSchema, context.Convention),
            alias
        );

        var items = shape?.Items ?? Columns(alias, RootColumns());

        var rootItems = Columns(alias, EntityColumns.SelectColumnNames(entity, context.Convention));

        var selection = new Selection(items, shape?.Joins ?? [], rootItems)
        {
            Distinct = query.Body.Select.Distinct,
            ReadsChildren = readsChildren || items.OfType<CollectionItem>().Any(),
        };

        return stages.Assemble(table, alias, selection);
    }

    // Rows that are equal are one, so what orders them has to be a part of them.
    private void CheckKeysOfDistinct(SelectBlock statement)
    {
        if (!statement.Distinct)
        {
            return;
        }

        var selected = statement.Items.OfType<ExpressionItem>().Select(x => x.Expr).ToList();

        if (statement.Items.OfType<CollectionItem>().Any())
        {
            context.Report(
                DiagnosticDescriptors.InvalidCollectionUse,
                "distinct rows have no collection"
            );
        }

        if (statement.OrderBy.Any(x => !selected.Contains(x.Expr)))
        {
            context.Report(DiagnosticDescriptors.UnselectedDistinctKey);
        }
    }

    private List<string> RootColumns() =>
        query.IsProjection
            ? query
                .ProjectionFields.Select(x =>
                    EntityColumns.ValueColumn(
                        root.Model.Properties.First(p => p.Name == x.Name),
                        context.Convention
                    )
                )
                .ToList()
            : EntityColumns.SelectColumnNames(root.Model, context.Convention);

    // Each column says its type, which distinct rows are told apart as.
    private IReadOnlyList<SqlSelectItem> Columns(string? alias, IEnumerable<string> columns)
    {
        var types = root.Model.Properties.ToDictionary(
            x => EntityColumns.ValueColumn(x, context.Convention),
            x => GoodbType.From(x.DslType)
        );

        return
        [
            .. columns.Select(x => new ExpressionItem(new ColumnExpr(alias, x))
            {
                DistinctAs = types.TryGetValue(x, out var type) ? type : null,
            }),
        ];
    }
}
