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
)
{
    /// <summary>The databases that have no name for a function the query calls (042).</summary>
    public IReadOnlyList<UnavailableOn> Unavailable { get; init; } = [];

    /// <summary>The computed members that the query reads, each where it is named (106).</summary>
    public IReadOnlyList<ReadMember> Members { get; init; } = [];

    /// <summary>The first row lock of the query, as <c>lock j to update</c>; null without one (059).</summary>
    public string? RowLock { get; init; }
}

/// <summary>Checks a query against the schema and builds its SELECT in the same pass.</summary>
internal sealed class QueryPlanner(PlanningContext context)
{
    private readonly QueryModel query = context.Query;

    private readonly CatalogEntity root = context.Root;

    // The queries that are the source, where it is no table (098).
    private RowSource? _combined;

    // What is given by itself (114, 127).
    private string ValueAlone =>
        query.Composition is { } composed
            ? ExpressionText.Shown(composed.Members[0].Value)
            : $"{query.Alias}.{query.ProjectionFields[0].Name}";

    private bool IsPathAlone => query.Composition?.Members[0].Value is null or NameExpression;

    /// <summary>Returns the plan, or <see langword="null"/> after reporting why the query cannot be generated.</summary>
    public PlannedQuery? Plan()
    {
        var errorsBefore = context.Errors;
        var isResultReadable = CheckResult();
        context.IsUnreadable |= !isResultReadable;

        var called = context.Called;
        var (scope, collections) = CreateScope(called);
        var uses = context.UsesIn(query.Body);
        var named = NameBeforeLoop(scope, collections, uses);

        if (query.Body.ReadsQueries)
        {
            if (PlanSource(scope, collections, named) is not { } combined)
            {
                return null;
            }

            _combined = combined.Source;
            context.Names?.Describe(query.Body.Location, CombinedRow.NameOf(combined.Row));
        }

        var clauses = query.Body.Clauses.ToList();
        var stages = new QueryStages();

        var planner = new ClausePlanner(scope, context, stages, uses)
        {
            OuterNames = named,
            RootAlias = query.Alias,
            Source = root,
        };

        scope.Computed = new ComputedValues(scope, context, stages, query.Alias, root);
        scope.Loop = new RowLoop(stages, query.Alias, root, context) { Values = scope.Computed };

        // The values of the result are bound before those of the keys and the page that end the query. An 'order by'
        // after 'skip' or 'take' seals the page before 'select', so include it here too.
        var last = LastStageBoundary(clauses);

        planner.Read(clauses.Take(last + 1));

        var children = collections.Count;
        var shape = isResultReadable ? Records(scope) : null;
        var readsChildren = collections.Count > children || ComputesChildren(stages);

        planner.Read(clauses.Skip(last + 1));

        CheckOne(stages, scope, shape);

        var rowLocks =
            query.Body.Locks.Count > 0
                ? new RowLockPlanner(scope, context, stages).Plan(query.Body.Locks)
                : [];

        // What could not be planned says nothing of what it would have built.
        if (context.Errors == errorsBefore && !context.IsUnreadable)
        {
            ShapePlanner.ReportTargetsThatBuildNothing(context, shape);
        }

        // A shape over a refused declaration is not readable, and that is reported with the schema.
        if (context.Errors > errorsBefore || context.IsUnreadable)
        {
            return null;
        }

        var statement = Select(shape, stages, readsChildren, rowLocks) with
        {
            Held = [.. context.Held],
        };

        CheckKeysOfDistinct(statement);

        return context.Errors > errorsBefore || called.AnyWasRefused
            ? null
            : new PlannedQuery(statement, scope.Binds, shape, context.NonNegative)
            {
                Unavailable = called.Unavailable,
                Members = called.Members,
                RowLock = query.Body.Locks is { Count: > 0 } locks ? locks[0].Written : null,
            };
    }

    /// <summary>
    /// What a row of the queries that are the source is (098), or <see langword="null"/> after reporting what is wrong
    /// with them.
    /// </summary>
    public CatalogEntity? RowOfTheSource()
    {
        var called = context.Called;
        var (scope, collections) = CreateScope(called);

        var named = NameBeforeLoop(scope, collections, context.UsesIn(query.Body));

        return PlanSource(scope, collections, named)?.Row;
    }

    private (UnitScope Scope, CollectionPlanner Collections) CreateScope(CalledFunctions called)
    {
        var scope = new UnitScope(
            new UnitContext(
                query.Name,
                query.Alias,
                root,
                query.Parameters,
                context.Entities,
                context.Convention,
                context.Module,
                called
            )
            {
                QualifiesRoot = IsRelational,
                AliasLocation = query.Body.Location,
                Names = context.Names,
                IsOfAView = query.IsOfAView,
            },
            context.Diagnostics
        );

        var collections = new CollectionPlanner(scope, context);
        scope.Collections = collections;
        scope.Aggregates = new AggregatePlanner(scope, context, collections);

        return (scope, collections);
    }

    // What a 'let' names before the 'from' (107) reads no row of it.
    private VisibleNames NameBeforeLoop(
        UnitScope scope,
        CollectionPlanner collections,
        IReadOnlyDictionary<LetClause, LetUse> uses
    )
    {
        var row = scope.Capture();
        scope.Use(VisibleNames.Empty);

        new LetsBeforePlanner(scope, context, collections).Declare(query.Body, uses);

        var named = scope.Capture();
        scope.Use(row);

        foreach (var let in query.Body.LetsBefore)
        {
            scope.Declare(let.Name, named.Lets[let.Name]);
        }

        return named;
    }

    // Among no name but those of the queries: the row of the source is none of theirs.
    private CombinedRows? PlanSource(
        UnitScope scope,
        CollectionPlanner collections,
        VisibleNames named
    )
    {
        var lexical = scope.Enter();
        scope.Use(named);

        var planned = new CombinedRowsPlanner(scope, context, collections).Plan(
            query.Body.SourceQueries,
            query.Alias,
            query.Alias
        );

        scope.Leave(lexical);

        return planned;
    }

    private ShapePlan? Records(UnitScope scope)
    {
        var planner = new ShapePlanner(scope, context);

        return query.IsShaped ? planner.Shape(ResultType(), query, root)
            : ProjectsShape ? planner.Projection(ResultType(), query, root)
            : query is { SelectsOneValue: true, IsComposed: true }
                ? planner.SingleValue(ResultType(), query)
            : query.IsComposed ? planner.Composition(ResultType(), query)
            : null;
    }

    // Once every clause is read, and only where each of them was: what was not says nothing of how many rows there are.
    private void CheckOne(QueryStages stages, UnitScope scope, ShapePlan? shape)
    {
        if (query.Body.Select.One is not { } one || scope.Errors > 0)
        {
            return;
        }

        var proof = new OneRowProof(context.Entities, context.Convention, scope.Binds, around: []);

        var source = new ReadRow(query.Alias, query.Body.ReadsQueries ? null : root);

        if (proof.OfQuery(stages, source) is { } several)
        {
            context.Diagnostics.Add(several.At(one, $"Query '{query.Name}'"));
        }

        if (query.SelectsOneValue && MayGiveNull(shape))
        {
            context.Diagnostics.Add(
                LoneOptionalMember.At(
                    one,
                    $"Query '{query.Name}'",
                    "select one",
                    ValueAlone,
                    IsPathAlone ? ValueAlone : $"name = {ValueAlone}"
                )
            );
        }
    }

    // One that could not be planned is said already.
    private bool MayGiveNull(ShapePlan? shape) =>
        query.ProjectionFields.Count == 0 || shape is not null
            ? shape?.ValueType is { IsNullable: true }
            : root.Model.Properties.Any(x =>
                x.Name == query.ProjectionFields[0].Name && x.IsNullable
            );

    // A projection that names a collection of values (047) or a to-one reference key (086) reads it as a shape does.
    private bool ProjectsShape =>
        query.ProjectionFields.Any(x =>
            root.Model.StorageOf(x.Name) is { IsReadByRows: true }
            || root.Model.References.Any(r => r.Kind == ReferenceKind.Ref && r.Name == x.Name)
        );

    private bool IsRelational =>
        query.IsRelational || ProjectsShape || WritesBody || AsksLengthOfAMember;

    // A length was written after a path (105), and a view whose text is converted has to give the SQL that made it.
    private bool AsksLengthOfAMember =>
        query
            .Body.WrittenInLoop.SelectMany(x => x.DescendantsAndSelf())
            .OfType<FunctionExpression>()
            .Any(x =>
                !x.IsOfTheDatabase
                && x.Name == LanguageFunctions.Length.Name
                && x.Arguments.Count > 0
                && x.Arguments[0] is NameExpression { Segments.Count: > 1 }
                && !(
                    x.IsNamedAlone
                    && context.Entities.Functions.Find(context.Module, x.Name) is not null
                )
            );

    // What it is given may be computed before the clause (103), beside the row, which then needs its name.
    private bool WritesBody =>
        query.Body.WrittenInLoop.SelectMany(x => x.DescendantsAndSelf()).Any(context.MayWriteBody);

    private static bool ComputesChildren(QueryStages stages) =>
        stages.Current.Steps.OfType<ComputeJoin>().Any(x => x.Value is not ColumnExpr);

    // The names of the select list; expressions are checked while they are translated.
    private bool CheckResult()
    {
        var entity = root.Model;

        foreach (var field in query.ProjectionFields)
        {
            if (
                entity.Properties.All(x => x.Name != field.Name)
                && entity.StorageOf(field.Name) is not { IsReadByRows: true }
                && entity.References.All(r => r.Kind != ReferenceKind.Ref || r.Name != field.Name)
            )
            {
                context.Report(
                    DiagnosticDescriptors.UnknownQueryColumn,
                    field.Location,
                    field.Name,
                    entity.Name
                );
            }
        }

        if (
            query.IntoType is not null
            && (query.SelectsOneValue || (!query.IsComposed && !query.IsShaped))
        )
        {
            context.Report(DiagnosticDescriptors.IntoWithoutObject);
        }

        // After a 'group' the row and its members are out of reach.
        if (
            query.Body is { Select.IsValueAlone: true, Group: null }
            && ParameterForMember.Of(
                query.Composition?.Members[0].Value,
                root,
                query.Alias,
                context.Entities
            )
                is { } taken
        )
        {
            context.Diagnostics.Add(taken);
        }

        var nodes = ReadNodes();

        var isReadable =
            nodes is not { } shaped
            || new ShapeValidator(
                query.Name,
                context.Entities,
                context.Diagnostics,
                context.Names
            ).Validate(shaped, root, ResultType(), query.Body.Select.Into);

        context.Diagnostics.AddRange(ResultMemberProblems());

        return isReadable;
    }

    // What the result reads, as the nodes of a shape; null where it has none.
    private EquatableArray<ShapeNode>? ReadNodes() =>
        ProjectsShape ? ShapePlanner.NodesOf(query) : query.Shape?.Nodes;

    private string ResultType() =>
        GroupName.ResultTypeName(query.Group, Naming.ToPascalCase(query.Name));

    // The members of the record a composition or a projection returns; ShapeValidator has those of a shape.
    private IEnumerable<DiagnosticInfo> ResultMemberProblems()
    {
        // One value has no record.
        if (query.SelectsOneValue)
        {
            return [];
        }

        var type = new GeneratedType(ResultType(), $"a result member of query '{query.Name}'")
        {
            IsOfTheUser = query.IntoType is not null,
        };

        if (!query.IsComposed)
        {
            return GeneratedName.Check(
                type,
                query.ProjectionFields.Select(x => SelectedMembers.Listed(x, root))
            );
        }

        return GeneratedName.Check(
            type,
            query.Composition!.Members.Select(x => SelectedMembers.Selected(x.Name, x.Location))
        );
    }

    private SelectBlock Select(
        ShapePlan? shape,
        QueryStages stages,
        bool readsChildren,
        EquatableArray<SqlRowLock> rowLocks
    )
    {
        var entity = root.Model;
        var alias = IsRelational ? query.Alias : null;

        var source =
            _combined
            ?? new TableSource(
                EntityTables.Of(entity, root.DefaultSchema, context.Convention),
                alias
            );

        var items = shape?.Items ?? Items(RootExpressions(alias));
        var rootItems = Items(EntityExpressions(alias));

        var selection = new Selection(items, shape?.Joins ?? [], rootItems)
        {
            Distinct = query.Body.Select.Distinct,
            ReadsChildren = readsChildren || items.OfType<CollectionItem>().Any(),
            Locks = rowLocks,
        };

        return stages.Assemble(source, alias, selection);
    }

    private void CheckKeysOfDistinct(SelectBlock statement)
    {
        if (statement.Distinct && statement.Items.OfType<CollectionItem>().Any())
        {
            context.Report(
                DiagnosticDescriptors.InvalidCollectionUse,
                "distinct rows have no collection"
            );
        }

        context.CheckDistinct(statement);
    }

    private IEnumerable<ColumnExpr> RootExpressions(string? alias) =>
        query.IsProjection
            ? query.ProjectionFields.Select(x =>
                RootColumn(alias, root.Model.Properties.First(p => p.Name == x.Name))
            )
            : EntityExpressions(alias);

    // Every column of the entity, in the order its materializer reads them.
    private List<ColumnExpr> EntityExpressions(string? alias) =>
        EntityColumns.InSelectOrder(
            root.Model,
            x => context.Entities.ColumnsOf(root, x, context.Convention),
            property => RootColumn(alias, property),
            (_, column) => new ColumnExpr(alias, column.Column, column.Stored)
        );

    private ColumnExpr RootColumn(string? alias, PropertyModel property) =>
        context.Entities.ColumnOf(root, property, alias, context.Convention);

    // Each column of a value says its type, which distinct rows are told apart as.
    private IReadOnlyList<SqlSelectItem> Items(IEnumerable<ColumnExpr> columns)
    {
        var values = new HashSet<string>(
            root.Model.Properties.Select(x => EntityColumns.ValueColumn(x, context.Convention))
        );

        return
        [
            .. columns.Select(x => new ExpressionItem(x)
            {
                ValueType = values.Contains(x.Column) ? x.Type : null,
            }),
        ];
    }

    private static int LastStageBoundary(List<QueryClause> clauses)
    {
        var last = -1;
        var hasPaged = false;

        for (var i = 0; i < clauses.Count; i++)
        {
            var clause = clauses[i];

            if (clause is SkipClause or TakeClause)
            {
                hasPaged = true;

                continue;
            }

            if (clause is WhereClause or LetClause or JoinClause or GroupClause or PickClause)
            {
                last = i;
                hasPaged = false;

                continue;
            }

            if (hasPaged && clause is OrderClause)
            {
                last = i;
                hasPaged = false;
            }
        }

        return last;
    }
}
