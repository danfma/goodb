using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// The members after a <c>returning</c> that names a reference, or what is under one. They are read as a <c>select</c> of
/// the same members reads them, so both give one type, and what needs a join is refused: a write gives back its row alone.
/// </summary>
internal sealed class ReturnedMembers
{
    private readonly CommandModel _command;
    private readonly CatalogEntity _root;
    private readonly string _module;
    private readonly EntityCatalog _entities;
    private readonly NamingConvention _convention;
    private readonly EquatableArray<SelectedMember> _members;

    private ReturnedMembers(
        CommandModel command,
        EquatableArray<SelectedMember> members,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        _command = command;
        _members = members;
        _root = root;
        _module = module;
        _entities = entities;
        _convention = convention;
    }

    private LocationInfo Location => _command.AliasLocation!;

    /// <summary>What is wrong with them, where the row does not hold one.</summary>
    public IReadOnlyList<DiagnosticInfo> Problems()
    {
        var problems = new List<DiagnosticInfo>();
        ReadAll(problems, names: null);

        return problems;
    }

    /// <summary>Tells <paramref name="names"/> what each name in them is.</summary>
    public void TellNames(NameIndex names) => ReadAll([], names);

    /// <summary>The value that is all the command returns, or null where it returns a record or the value is refused.</summary>
    public Operand? Alone()
    {
        if (_command.Returning is not { Kind: ReturningKind.Scalar })
        {
            return null;
        }

        var (scope, called) = CreateScope([], names: null);

        return Read(_members[0], scope, called);
    }

    /// <summary>The columns that the statement returns and what is made of them, once <see cref="Problems"/> has none.</summary>
    public ReturnedRow Plan()
    {
        var problems = new List<DiagnosticInfo>();
        var (scope, called) = CreateScope(problems, names: null);
        var query = AsQuery();

        var context = new PlanningContext(
            query,
            _module,
            _command.NameLocation?.FilePath ?? string.Empty,
            _root,
            _entities,
            _convention,
            problems,
            called
        );

        scope.Collections = new CollectionPlanner(scope, context);
        var planner = new ShapePlanner(scope, context);

        var plan =
            _command.Returning!.Kind == ReturningKind.Scalar
                ? planner.SingleValue(_command.ResultTypeName, query)
                : planner.Composition(_command.ResultTypeName, query);

        // What they read was judged before, so this is an error of the generator and not of the user.
        if (plan is null || problems.Count > 0)
        {
            throw new InvalidOperationException(
                $"What '{_command.Name}' returns was judged to be in its row, and has no plan."
            );
        }

        return ReturnedRow.Of(plan);
    }

    private void ReadAll(List<DiagnosticInfo> problems, NameIndex? names)
    {
        var (scope, called) = CreateScope(problems, names);

        foreach (var member in _members)
        {
            Read(member, scope, called);
        }
    }

    private Operand? Read(SelectedMember member, UnitScope scope, CalledFunctions called)
    {
        var joinsBefore = scope.Joins.Count;
        var computedBefore = called.Members.Count;
        var value = ValueOf(member);

        if (new PredicateTranslator(scope).ReadWhole(value) is not { } operand)
        {
            return null;
        }

        if (called.Members.Count > computedBefore)
        {
            scope.Report(
                DiagnosticDescriptors.FunctionNotCalledHere,
                value.Location,
                called.Members[called.Members.Count - 1].Member.Function.Name,
                "a 'returning'",
                ReasonsOfNoCall.ReturningTakesWhatIsHeld
            );

            return null;
        }

        if (scope.Joins.Count > joinsBefore)
        {
            scope.Report(
                DiagnosticDescriptors.InvalidOperand,
                value.Location,
                $"'{value.Path}' is not in the row that 'returning' gives, which holds of a reference its key alone, as '{value.UpTo(2).Path}'; read it in a query"
            );

            return null;
        }

        if (operand.Key is null && ReturnedColumns.ColumnOf(operand.Sql) is null)
        {
            scope.Report(new RefusedValue(value.Path, value.Location).Refusal());

            return null;
        }

        return operand;
    }

    private (UnitScope Scope, CalledFunctions Called) CreateScope(
        List<DiagnosticInfo> diagnostics,
        NameIndex? names
    )
    {
        var called = new CalledFunctions();

        var unit = new UnitContext(
            _command.Name,
            _command.Alias,
            _root,
            _command.Parameters,
            _entities,
            _convention,
            _module,
            called
        )
        {
            AliasLocation = _command.AliasLocation,
            Names = names,
        };

        var scope = new UnitScope(unit, diagnostics)
        {
            Filtered = FilterPresence.AfterTheWrite(_command, _root, _entities, _convention),
        };

        return (scope, called);
    }

    private NameExpression ValueOf(SelectedMember member) =>
        member.Path
        ?? ComputedSelection.ValueOf(_command.Alias, member.Name, member.Location ?? Location);

    // The query whose 'select' has the same members.
    private QueryModel AsQuery() =>
        new(
            _command.Name,
            _command.Parameters,
            new QueryBlockModel(
                _command.Alias,
                _command.RootEntity,
                new EquatableArray<NameSegment>([new NameSegment(_command.RootEntity, Location)]),
                new EquatableArray<QueryClause>([]),
                new SelectModel(
                    new EquatableArray<SelectedMember>([]),
                    Composition: new FreeComposition(
                        new EquatableArray<CompositionMember>([
                            .. _members.Select(x => new CompositionMember(
                                x.Name,
                                ValueOf(x),
                                x.Location ?? Location
                            )),
                        ])
                    )
                ),
                Location
            ),
            NameLocation: _command.NameLocation
        );

    /// <summary>Those of the command, or null where it returns none of a reference.</summary>
    public static ReturnedMembers? Of(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        command.Returning is { RefusedValue: null } returning
        && returning.Members.Any(x => x.Path is not null || IsReference(root.Model, x.Name))
            ? new ReturnedMembers(command, returning.Members, root, module, entities, convention)
            : null;

    /// <summary>Whether <paramref name="member"/> is a reference to one entity, whose key the row holds.</summary>
    public static bool IsReference(EntityModel entity, string member) =>
        entity.References.Any(x => x.Kind == ReferenceKind.Ref && x.Name == member);

    /// <summary>
    /// The optional member that is all the command returns, or null. Where there may be no row, a null of it would not say
    /// whether there was one.
    /// </summary>
    public static SelectedMember? LoneOptional(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        if (command.Returning is not { Kind: ReturningKind.Scalar } returning)
        {
            return null;
        }

        var member = returning.Members[0];

        var mayBeMissing = Of(command, root, module, entities, convention) is { } ofReference
            ? ofReference.Alone() is { CanBeNull: true }
            : root.Model.Properties.Any(x => x.Name == member.Name && x.IsNullable)
                && !FilterPresence
                    .AfterTheWrite(command, root, entities, convention)
                    .Members.Contains(member.Name);

        return mayBeMissing ? member : null;
    }
}
