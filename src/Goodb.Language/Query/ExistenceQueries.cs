using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// <c>any(from …)</c> and <c>all(from …)</c> in the <c>where</c> of an update and of a delete (104), which are translated
/// as those of a query are. Nothing else of the mutation reads a collection.
/// </summary>
internal sealed class ExistenceQueries
{
    private readonly UnitScope _scope;
    private readonly PlanningContext _context;
    private readonly CollectionPlanner _collections;
    private readonly AggregatePlanner _aggregates;

    /// <param name="scope">The names of the command.</param>
    /// <param name="command">The update or the delete.</param>
    /// <param name="terminal">The last command of the mutation, which has its name and its parameters.</param>
    /// <param name="diagnostics">Where a query that cannot be written is reported.</param>
    public ExistenceQueries(
        UnitScope scope,
        CommandModel command,
        CommandModel terminal,
        List<DiagnosticInfo> diagnostics
    )
    {
        var unit = scope.Unit;
        var location = command.Filters[0].Condition.Location;

        // The planners ask the unit around for its names: what they need of a write is its row and its conditions.
        var around = new QueryModel(
            terminal.Name,
            terminal.Parameters,
            new QueryBlockModel(
                command.Alias,
                command.RootEntity,
                new EquatableArray<NameSegment>([new NameSegment(command.RootEntity, location)]),
                new EquatableArray<QueryClause>([.. command.Filters]),
                new SelectModel(new EquatableArray<SelectedMember>([])),
                location
            ),
            NameLocation: terminal.NameLocation
        )
        {
            Unfinished = terminal.Unfinished,
        };

        _scope = scope;

        _context = new PlanningContext(
            around,
            unit.Module,
            location.FilePath,
            unit.Root,
            unit.Entities,
            unit.Convention,
            diagnostics
        )
        {
            Names = unit.Names,
        };

        _collections = new CollectionPlanner(scope, _context);
        _aggregates = new AggregatePlanner(scope, _context, _collections);
    }

    /// <summary>The caller's values that must not be negative, as those of a <c>take</c> inside.</summary>
    public IReadOnlyList<QueryParameter> NonNegative => _context.NonNegative;

    /// <summary>Whether a query reads what cannot be read, which is reported with the schema.</summary>
    public bool IsUnreadable => _context.IsUnreadable;

    /// <summary>Whether <paramref name="call"/> is one that a write takes: over a query, written in full.</summary>
    public static bool Takes(AggregateCallExpression call) =>
        AggregateFunctions.IsOfWrites(call.Kind)
        && call.Each is null
        && call.Argument is SubqueryExpression { IsOfAggregate: true };

    /// <summary>The condition, or null after reporting why there is none.</summary>
    public Operand? Read(AggregateCallExpression call)
    {
        _scope.Collections = _collections;
        _scope.Aggregates = _aggregates;
        _scope.Loop = new RowLoop(new QueryStages(), _scope.Unit.Alias, _scope.Unit.Root, _context);

        try
        {
            return _aggregates.Read(call);
        }
        finally
        {
            _scope.Collections = null;
            _scope.Aggregates = null;
            _scope.Loop = null;
        }
    }
}
