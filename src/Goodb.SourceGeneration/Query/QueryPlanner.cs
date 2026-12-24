using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Query;

/// <summary>What the generated method of a query runs and reads.</summary>
/// <param name="Statement">The SELECT.</param>
/// <param name="Binds">The values it binds, in the order of its parameter numbers.</param>
/// <param name="Shape">The plan of a shaped result, or null.</param>
/// <param name="NonNegative">The caller's values that must not be negative.</param>
internal sealed record PlannedQuery(
    SqlStatement Statement,
    IReadOnlyList<SqlBind> Binds,
    ShapePlan? Shape,
    IReadOnlyList<QueryParameter> NonNegative
);

/// <summary>Checks a query against the schema and builds its SELECT in the same pass.</summary>
internal sealed class QueryPlanner(
    QueryModel query,
    EntityModel entity,
    string schema,
    string filePath,
    IReadOnlyDictionary<string, (EntityModel Entity, string Schema)> entities,
    NamingConvention convention,
    List<DiagnosticInfo> diagnostics
)
{
    /// <summary>Returns the plan, or <see langword="null"/> after reporting why the query cannot be generated.</summary>
    public PlannedQuery? Plan()
    {
        var errorsBefore = ErrorCount();

        CheckResult();

        var scope = new UnitScope(
            new UnitContext(query.Name, query.Alias, entity, query.Parameters, entities, convention)
            {
                QualifiesRoot = query.IsRelational,
            },
            diagnostics
        );

        var where = WhereClauses.Translate(query.Filters, scope, query.Parameters);
        var skip = Limit(query.Skip, "skip", scope);
        var take = Limit(query.Take, "take", scope);
        CheckOrderOfPage();

        if (ErrorCount() > errorsBefore)
        {
            return null;
        }

        var shape = query.IsShaped
            ? new ShapePlanner(convention, entities).Plan(
                Naming.ToPascalCase(query.Name) + "Result",
                query,
                entity
            )
            : null;

        var nonNegative = new[] { query.Skip, query.Take }
            .Select(x => x?.Parameter?.Name)
            .Where(x => x is not null)
            .Distinct()
            .Select(x => query.Parameters.First(p => p.Name == x))
            .ToList();

        return new PlannedQuery(
            Select(shape, where, scope.Joins, take, skip),
            scope.Binds,
            shape,
            nonNegative
        );
    }

    // Translated after the conditions, so a bound value takes the next parameter number.
    private SqlLimit? Limit(PageBound? bound, string keyword, UnitScope scope)
    {
        if (bound is null)
        {
            return null;
        }

        var written = bound.Parameter is { } named
            ? "@" + named.Name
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
                $"'{keyword}' takes an integer, and '@{parameter.Name}' is {operand.Type.Name}"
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

    // The select list and the order by; the conditions are checked while they are translated.
    private void CheckResult()
    {
        foreach (var field in query.ProjectionFields)
        {
            CheckColumn(field);
        }

        foreach (var term in query.OrderBy)
        {
            CheckColumn(term.Column);

            if (
                entity.Properties.FirstOrDefault(x => x.Name == term.Column) is { } member
                && ValueComparison.CheckSort(query.Name, filePath, member) is { } unsortable
            )
            {
                diagnostics.Add(unsortable);
            }
        }

        if (query.IsShaped)
        {
            new ShapeValidator(query.Name, filePath, entities, diagnostics).Validate(
                query.Shape!.Nodes,
                entity
            );
        }

        if (query.IsComposed)
        {
            CheckComposition();
        }
    }

    private void CheckColumn(string column)
    {
        if (entity.Properties.All(x => x.Name != column))
        {
            Report(DiagnosticDescriptors.UnknownQueryColumn, column, entity.Name);
        }
    }

    private void CheckComposition()
    {
        var names = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var member in query.Composition!.Members)
        {
            if (!names.Add(member.Name))
            {
                Report(DiagnosticDescriptors.DuplicateCompositionMember, member.Name);
            }

            if (NavigationPath.Resolve(entity, [.. member.Path], entities, out var failure) is null)
            {
                Report(
                    DiagnosticDescriptors.UnknownQueryColumn,
                    member.Path[failure!.Segment],
                    failure.Owner.Name
                );
            }
        }
    }

    private void Report(DiagnosticDescriptor descriptor, params string[] details) =>
        diagnostics.Add(
            new DiagnosticInfo(
                descriptor,
                new LocationInfo(filePath, default, default),
                new EquatableArray<string>([query.Name, .. details])
            )
        );

    private SqlStatement Select(
        ShapePlan? shape,
        IReadOnlyList<SqlExpr> where,
        IReadOnlyList<SqlJoin> filterJoins,
        SqlLimit? take,
        SqlLimit? skip
    )
    {
        var table = new TableRef(
            schema,
            NamingConventions.Resolve(entity.Name, entity.NameOverride, convention)
        );

        var alias = query.IsRelational ? query.Alias : null;

        var orderBy = query
            .OrderBy.Select(x =>
            {
                var member = entity.Properties.First(p => p.Name == x.Column);

                return new SqlOrderExpr(
                    new ColumnExpr(alias, ColumnName(member)),
                    x.Descending,
                    GoodbType.From(member.DslType),
                    member.IsNullable
                );
            })
            .ToList();

        if (!query.IsRelational)
        {
            return new SelectStatement(table, RootColumns(), where, orderBy, take, skip);
        }

        var joins = shape?.Joins.ToList() ?? [];
        var items = shape?.Items ?? (query.IsComposed ? CompositionItems(joins) : RootItems());

        var pagesFirst = (take ?? skip) is not null && items.OfType<CollectionItem>().Any();

        // A derived table needs the filter's joins inside it; the shape keeps its own outside.
        if (!pagesFirst)
        {
            joins.AddRange(
                filterJoins.Where(x => joins.All(j => j.Target.Alias != x.Target.Alias))
            );
        }

        return new JoinedSelectStatement(
            new FromItem(table, query.Alias),
            joins,
            items,
            where,
            orderBy,
            take,
            skip
        )
        {
            PageJoins = pagesFirst ? filterJoins : null,
        };
    }

    private List<string> RootColumns() =>
        query.IsProjection
            ? query
                .ProjectionFields.Select(x => ColumnName(entity.Properties.First(p => p.Name == x)))
                .ToList()
            : EntityColumns.SelectColumnNames(entity, convention);

    private IReadOnlyList<SqlSelectItem> RootItems() =>
        [.. RootColumns().Select(x => new ExpressionItem(new ColumnExpr(query.Alias, x)))];

    // One column per named member, with the joins its path needs.
    private IReadOnlyList<SqlSelectItem> CompositionItems(List<SqlJoin> joins) =>
        [
            .. query.Composition!.Members.Select(x =>
            {
                var path = NavigationPath.Resolve(entity, [.. x.Path], entities, out _)!;
                var owner = JoinPath.Add(path, query.Alias, joins, convention);

                return new ExpressionItem(new ColumnExpr(owner, ColumnName(path.Member)));
            }),
        ];

    private string ColumnName(PropertyModel property) =>
        NamingConventions.Resolve(property.Name, property.NameOverride, convention);
}
