using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Plans a query without <c>from</c> (042, 056): checks its rules and builds its single-row SELECT.</summary>
internal sealed class RowlessQueryPlanner(PlanningContext context)
{
    private readonly QueryModel query = context.Query;

    /// <summary>Returns the plan, or <see langword="null"/> after reporting why the query cannot be generated.</summary>
    public PlannedQuery? Plan()
    {
        var errorsBefore = context.Errors;
        var members = query.Composition!.Members;

        CheckResult(members);

        var called = new CalledFunctions();
        var scope = CreateScope(called);
        var clauses = query.Body.Clauses.ToList();
        var stages = new QueryStages();

        var clausePlanner = new ClausePlanner(
            scope,
            context,
            stages,
            LetUses.Of(clauses, query.Body.Select.Expressions, context.ReadsOf)
        )
        {
            OuterNames = VisibleNames.Empty,
            RootAlias = SingleRowSource.AliasName,
            Source = null,
        };

        scope.Computed = new ComputedValues(scope, context, stages, root: null, source: null);

        clausePlanner.Read(clauses);

        var shape = members.Count > 0 ? PlanShape(scope) : null;

        if (context.Errors == errorsBefore && !context.IsUnreadable)
        {
            ShapePlanner.ReportTargetsThatBuildNothing(context, shape);
        }

        if (
            context.Errors > errorsBefore
            || context.IsUnreadable
            || called.AnyWasRefused
            || shape is null
        )
        {
            return null;
        }

        return new PlannedQuery(
            BuildStatement(stages, shape),
            scope.Binds,
            shape,
            context.NonNegative
        )
        {
            Unavailable = called.Unavailable,
        };
    }

    private UnitScope CreateScope(CalledFunctions called)
    {
        var scope = new UnitScope(
            new UnitContext(
                query.Name,
                string.Empty,
                context.Root,
                query.Parameters,
                context.Entities,
                context.Convention,
                context.Module,
                called
            )
            {
                ReadsRow = false,
                WithoutFrom = true,
                Names = context.Names,
            },
            context.Diagnostics
        );

        var collections = new CollectionPlanner(scope, context);
        scope.Collections = collections;
        scope.Aggregates = new AggregatePlanner(scope, context, collections);

        return scope;
    }

    private void CheckResult(EquatableArray<CompositionMember> members)
    {
        if (members.Count == 0)
        {
            context.Diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.SelectWithoutFrom,
                    query.NameLocation!,
                    new EquatableArray<string>([query.Name, "it selects nothing"])
                )
            );
        }

        if (query.IntoType is not null && query.SelectsOneValue)
        {
            context.Report(
                DiagnosticDescriptors.IntoWithoutObject,
                query.Body.Select.Into!.Location
            );
        }

        if (query.SelectsOneValue)
        {
            return;
        }

        var type = new GeneratedType(ResultType(), $"a result member of query '{query.Name}'")
        {
            IsOfTheUser = query.IntoType is not null,
        };

        context.Diagnostics.AddRange(
            GeneratedName.Check(
                type,
                members.Select(x => new DeclaredMember(
                    x.Name,
                    Naming.ToPascalCase(x.Name),
                    x.Location,
                    "write another name before '='"
                ))
            )
        );
    }

    private ShapePlan? PlanShape(UnitScope scope)
    {
        var planner = new ShapePlanner(scope, context);

        return query.SelectsOneValue
            ? planner.SingleValue(ResultType(), query)
            : planner.Composition(ResultType(), query);
    }

    private string ResultType() =>
        GroupName.ResultTypeName(query.Group, Naming.ToPascalCase(query.Name));

    private static SelectBlock BuildStatement(QueryStages stages, ShapePlan shape) =>
        stages.Assemble(
            SingleRowSource.Instance,
            SingleRowSource.AliasName,
            new Selection(shape.Items, shape.Joins, [])
        );

    /// <summary>An empty entity for a query without <c>from</c>, which has no root row.</summary>
    public static CatalogEntity EmptyRoot(string module) =>
        new(
            new EntityModel(
                string.Empty,
                new EquatableArray<PropertyModel>([]),
                new EquatableArray<ReferenceModel>([]),
                NameOverride: null
            ),
            module,
            string.Empty,
            string.Empty
        );
}
