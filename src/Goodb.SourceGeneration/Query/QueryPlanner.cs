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
/// <param name="Shape">The plan of a shaped result, or null.</param>
/// <param name="NonNegative">The caller's values that must not be negative.</param>
/// <param name="Composition">The members of a composed result, in the order of its columns.</param>
internal sealed record PlannedQuery(
    SqlStatement Statement,
    IReadOnlyList<SqlBind> Binds,
    ShapePlan? Shape,
    IReadOnlyList<QueryParameter> NonNegative,
    IReadOnlyList<ComposedMember> Composition
);

/// <summary>One column of a composed result.</summary>
/// <param name="Name">The member name, as written.</param>
/// <param name="ClrType">The C# type of its value.</param>
/// <param name="DslType">The GoodbQL type of its value.</param>
/// <param name="CanBeNull">Whether a row may have no value for it.</param>
/// <param name="Sql">What the column selects.</param>
internal sealed record ComposedMember(
    string Name,
    string ClrType,
    GoodbType DslType,
    bool CanBeNull,
    SqlExpr Sql
);

/// <summary>Checks a query against the schema and builds its SELECT in the same pass.</summary>
internal sealed class QueryPlanner(
    QueryModel query,
    CatalogEntity root,
    string filePath,
    EntityCatalog entities,
    NamingConvention convention,
    List<DiagnosticInfo> diagnostics
)
{
    private readonly EntityModel entity = root.Model;

    private IReadOnlyList<SqlJoin> _compositionJoins = [];

    /// <summary>Returns the plan, or <see langword="null"/> after reporting why the query cannot be generated.</summary>
    public PlannedQuery? Plan()
    {
        var errorsBefore = ErrorCount();

        var isReadable = CheckResult();

        var scope = new UnitScope(
            new UnitContext(query.Name, query.Alias, root, query.Parameters, entities, convention)
            {
                QualifiesRoot = query.IsRelational,
            },
            diagnostics
        );

        var where = WhereClauses.Translate(query.Filters, scope, query.Parameters);
        var filterJoins = scope.Joins;
        var composition = Composition(scope);
        var (orderBy, orderJoins) = Order(scope);
        var skip = Limit(query.Skip, "skip", scope);
        var take = Limit(query.Take, "take", scope);
        CheckOrderOfPage();

        // A shape over a refused declaration is not readable, and that is reported with the schema.
        if (ErrorCount() > errorsBefore || !isReadable)
        {
            return null;
        }

        var shape = query.IsShaped
            ? new ShapePlanner(convention, entities).Plan(ResultType(), query, root)
            : null;

        var nonNegative = new[] { query.Skip, query.Take }
            .Select(x => x?.Parameter?.Name)
            .Where(x => x is not null)
            .Distinct()
            .Select(x => query.Parameters.First(p => p.Name == x))
            .ToList();

        var clauses = new Clauses(where, filterJoins, orderBy, orderJoins, take, skip);

        return new PlannedQuery(
            Select(shape, composition, clauses),
            scope.Binds,
            shape,
            nonNegative,
            composition
        );
    }

    private List<ComposedMember> Composition(UnitScope scope)
    {
        if (!query.IsComposed)
        {
            return [];
        }

        // The joins of the selected values are the statement's own, like those of a shape.
        var conditionJoins = scope.Joins;
        scope.Joins = [];
        var translator = new PredicateTranslator(scope);
        var members = new List<ComposedMember>();

        foreach (var member in query.Composition!.Members)
        {
            RefuseOptional(member.Value, scope, "select");

            if (translator.Read(member.Value) is not { } value)
            {
                continue;
            }

            var clrType = value.Member?.ClrType ?? ClrTypeOf(value.Type);

            members.Add(
                new ComposedMember(
                    member.Name,
                    clrType,
                    value.Type,
                    value.CanBeNull,
                    PredicateTranslator.Output(value)
                )
            );
        }

        _compositionJoins = scope.Joins;
        scope.Joins = conditionJoins;

        return members;
    }

    private (IReadOnlyList<SqlOrderExpr> Terms, IReadOnlyList<SqlJoin> Joins) Order(UnitScope scope)
    {
        var conditionJoins = scope.Joins;
        scope.Joins = [];
        var translator = new PredicateTranslator(scope);
        var terms = new List<SqlOrderExpr>();

        foreach (var term in query.OrderBy)
        {
            RefuseOptional(term.Key, scope, "order by");

            if (translator.Read(term.Key) is not { } key)
            {
                continue;
            }

            if (!term.Key.DescendantsAndSelf().OfType<NameExpression>().Any())
            {
                scope.Invalid(
                    term.Key.Location,
                    "'order by' takes a value of the row, not a fixed one"
                );
            }
            else if (!key.Type.IsSortable)
            {
                diagnostics.Add(
                    ValueComparison.Unsortable(
                        query.Name,
                        term.Key.Location,
                        key.Member?.Name,
                        key.Type
                    )
                );
            }

            terms.Add(new SqlOrderExpr(key.Sql, term.Descending, key.Type, key.CanBeNull));
        }

        var joins = scope.Joins;
        scope.Joins = conditionJoins;

        return (terms, joins);
    }

    // There is no 'when' on a selected value or on a key, so neither can depend on a value that may be omitted.
    private void RefuseOptional(Expression expression, UnitScope scope, string clause)
    {
        foreach (var used in expression.DescendantsAndSelf().OfType<ParameterExpression>())
        {
            if (query.Parameters.Any(x => x.Name == used.Name && x.IsOptional))
            {
                scope.Invalid(
                    used.Location,
                    $"'{used.Name}' is optional, and '{clause}' has no 'when' to leave it out"
                );
            }
        }
    }

    private static string ClrTypeOf(GoodbType type) =>
        TypeMap.TryMap(type, out var clrType)
            ? clrType
            : throw new System.InvalidOperationException($"No C# type for {type.Name}.");

    // Translated after the conditions, so a bound value takes the next parameter number.
    private SqlLimit? Limit(PageBound? bound, string keyword, UnitScope scope)
    {
        if (bound is null)
        {
            return null;
        }

        var written = bound.Parameter is { } named
            ? named.Name
            : bound.Literal.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var guards = WhereClauses.CheckGuards(
            bound.When,
            bound.Parameter is null ? [] : [bound.Parameter],
            keyword + " " + written,
            scope,
            query.Parameters
        );

        if (bound.Parameter is not { } parameter)
        {
            return new SqlLimit(false, 0, bound.Literal, guards);
        }

        scope.Guards = guards;
        var operand = scope.Parameter(parameter);
        scope.Guards = [];

        if (operand?.Sql is not ParamExpr bind)
        {
            return null;
        }

        if (!operand.Type.IsInteger)
        {
            scope.Invalid(
                parameter.Location,
                $"'{keyword}' takes an integer, and '{parameter.Name}' is {operand.Type.Name}"
            );
        }

        return new SqlLimit(true, bind.Index, 0, guards);
    }

    private void CheckOrderOfPage()
    {
        if (query.OrderBy.Count == 0 && (query.Skip ?? query.Take) is { } bound)
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.UnorderedPage,
                    bound.Location,
                    new EquatableArray<string>([query.Name])
                )
            );
        }
    }

    private int ErrorCount() =>
        diagnostics.Count(x => x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);

    // The names of the select list; expressions are checked while they are translated.
    private bool CheckResult()
    {
        foreach (var field in query.ProjectionFields)
        {
            if (entity.Properties.All(x => x.Name != field.Name))
            {
                Report(DiagnosticDescriptors.UnknownQueryColumn, field.Name, entity.Name);
            }
        }

        if (query.IntoType is not null && !query.IsComposed)
        {
            Report(DiagnosticDescriptors.IntoWithoutComposition);
        }

        var isReadable =
            !query.IsShaped
            || new ShapeValidator(query.Name, filePath, entities, diagnostics).Validate(
                query.Shape!.Nodes,
                root,
                ResultType()
            );

        diagnostics.AddRange(ResultMemberProblems());

        return isReadable;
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

    private void Report(DiagnosticDescriptor descriptor, params string[] details) =>
        diagnostics.Add(
            new DiagnosticInfo(
                descriptor,
                new LocationInfo(filePath, default, default),
                new EquatableArray<string>([query.Name, .. details])
            )
        );

    private SelectBlock Select(
        ShapePlan? shape,
        IReadOnlyList<ComposedMember> composition,
        Clauses clauses
    )
    {
        var table = EntityTables.Of(entity, root.DefaultSchema, convention);

        if (!query.IsRelational)
        {
            return new SelectBlock(
                new TableSource(table, Alias: null),
                [.. RootExpressions().Select(x => new ExpressionItem(x with { Alias = null }))]
            )
            {
                Where = clauses.Where,
                OrderBy = clauses.OrderBy,
                Take = clauses.Take,
                Skip = clauses.Skip,
            };
        }

        var joins = shape?.Joins.ToList() ?? [];

        var items =
            shape?.Items
            ?? (
                query.IsComposed
                    ? [.. composition.Select(x => new ExpressionItem(x.Sql))]
                    : RootItems()
            );

        Add(joins, _compositionJoins);

        var rows = new TableSource(table, query.Alias);
        var isPaged = (clauses.Take ?? clauses.Skip) is not null;

        if (!isPaged || !items.OfType<CollectionItem>().Any())
        {
            Add(joins, clauses.FilterJoins);
            Add(joins, clauses.OrderJoins);

            return new SelectBlock(rows, items)
            {
                Joins = [.. joins],
                Where = clauses.Where,
                OrderBy = clauses.OrderBy,
                Take = clauses.Take,
                Skip = clauses.Skip,
            };
        }

        // The page is chosen before the collections are read (016 FR-021), by a block with the joins that its
        // conditions and keys need. The block around it sorts again, so it needs those of the keys too.
        Add(joins, clauses.OrderJoins);
        var pageJoins = clauses.FilterJoins.ToList();
        Add(pageJoins, clauses.OrderJoins);

        var page = new SelectBlock(rows, RootItems())
        {
            Joins = [.. pageJoins],
            Where = clauses.Where,
            OrderBy = clauses.OrderBy,
            Take = clauses.Take,
            Skip = clauses.Skip,
        };

        return new SelectBlock(new BlockSource(page, query.Alias), items)
        {
            Joins = [.. joins],
            OrderBy = clauses.OrderBy,
        };
    }

    // Each path is joined once, under its alias.
    private static void Add(List<SqlJoin> joins, IReadOnlyList<SqlJoin> more) =>
        joins.AddRange(more.Where(x => joins.All(j => j.Target.Alias != x.Target.Alias)).ToList());

    private List<string> RootColumns() => [.. RootExpressions().Select(x => x.Column)];

    private IReadOnlyList<SqlSelectItem> RootItems() =>
        [.. RootExpressions().Select(x => new ExpressionItem(x))];

    private IEnumerable<ColumnExpr> RootExpressions() =>
        query.IsProjection
            ? query.ProjectionFields.Select(x =>
                RootColumn(entity.Properties.First(p => p.Name == x.Name))
            )
            : EntityColumns.InSelectOrder(entity, RootColumn, RootColumn);

    private ColumnExpr RootColumn(PropertyModel property) =>
        new(
            query.Alias,
            EntityColumns.ValueColumn(property, convention),
            GoodbType.From(property.DslType)
        );

    // A reference holds the key of its target.
    private ColumnExpr RootColumn(ReferenceModel reference) =>
        new(
            query.Alias,
            EntityColumns.ForeignKeyColumn(reference, convention),
            GoodbType.From(entities.Target(root, reference)!.KeyType)
        );

    /// <summary>What the clauses of the query translated to.</summary>
    private sealed record Clauses(
        IReadOnlyList<SqlExpr> Where,
        IReadOnlyList<SqlJoin> FilterJoins,
        IReadOnlyList<SqlOrderExpr> OrderBy,
        IReadOnlyList<SqlJoin> OrderJoins,
        SqlLimit? Take,
        SqlLimit? Skip
    );
}
