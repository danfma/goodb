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
/// What a <c>returning</c> gives that is more than members of the row as they are: a reference or what is under one (#418), a
/// name, a computed value (127). It is read as a <c>select</c> of the same reads it, so both give one type, and what needs
/// another row is refused: a write gives back its row alone.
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

    // A plain 'insert … else keep' runs both the insert and a follow-up select in one batch (080),
    // so both statements compute 'returning'. List 'else keep' computes it in the select alone.
    private bool ComputesReturningTwice =>
        _command is { Kind: CommandKind.Insert, Rows: null, Conflict.KeepsRefusedRow: true };

    /// <summary>What is wrong with them, where the row does not hold one.</summary>
    public IReadOnlyList<DiagnosticInfo> Problems()
    {
        var unread = new List<DiagnosticInfo>();
        ReadAll(unread, names: null);

        if (unread.Any(x => x.IsError))
        {
            return unread;
        }

        // A 'select' refuses some of what it can read, and only its plan says so. It says the warnings again.
        var problems = new List<DiagnosticInfo>();
        PlanOfSelect(problems, new CalledFunctions());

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

        return Read(_members[0], CreateScope([], names: null, new CalledFunctions()));
    }

    /// <summary>
    /// What the statement returns and what is made of it, once <see cref="Problems"/> has none; null where it reads a
    /// declaration that was refused, which is reported there.
    /// </summary>
    /// <param name="called">What the functions that the mutation calls say of it.</param>
    /// <param name="boundBefore">How many values the statement binds before those of its <c>returning</c>.</param>
    public ReturnedRow? Plan(CalledFunctions called, int boundBefore)
    {
        var problems = new List<DiagnosticInfo>();

        var planned = PlanOfSelect(problems, called);

        // What they read was judged before, so this is an error of the generator and not of the user.
        if (problems.Any(x => x.IsError))
        {
            throw new InvalidOperationException(
                $"What '{_command.Name}' returns was judged to be in its row, and has no plan."
            );
        }

        return planned is var (plan, binds) ? ReturnedRow.Of(plan, binds, boundBefore) : null;
    }

    private (ShapePlan Plan, IReadOnlyList<SqlBind> Binds)? PlanOfSelect(
        List<DiagnosticInfo> problems,
        CalledFunctions called
    )
    {
        var scope = CreateScope(problems, names: null, called);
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

        return plan is null ? null : (plan, scope.Binds);
    }

    private void ReadAll(List<DiagnosticInfo> problems, NameIndex? names)
    {
        var scope = CreateScope(problems, names, new CalledFunctions());

        foreach (var member in _members)
        {
            Read(member, scope);
        }
    }

    private Operand? Read(SelectedMember member, UnitScope scope)
    {
        var joinsBefore = scope.Joins.Count;
        var value = ValueOf(member);

        if (new PredicateTranslator(scope).ReadWhole(value) is not { } operand)
        {
            return null;
        }

        if (scope.Joins.Count > joinsBefore)
        {
            scope.Report(DiagnosticDescriptors.InvalidOperand, value.Location, BeyondTheRow(value));

            return null;
        }

        if (SqlInspect.ContainsSubquery(operand.Sql) || SqlInspect.ContainsAggregate(operand.Sql))
        {
            scope.Report(
                DiagnosticDescriptors.InvalidOperand,
                value.Location,
                $"'{ExpressionText.Shown(value)}' reads other rows, and 'returning' gives what is made of the row that was written; read it in a query"
            );

            return null;
        }

        if (ComputesReturningTwice && SqlInspect.CallsImpure(operand.Sql))
        {
            scope.Report(
                DiagnosticDescriptors.ArgumentNotHeld,
                value.Location,
                $"'{ExpressionText.Shown(value)}' calls a function of the database, and 'else keep' computes 'returning' in two statements; compute it in C# or in a query"
                    + PureAdvice.For(SqlInspect.KeptByPure(operand.Sql))
            );

            return null;
        }

        return operand;
    }

    // Whether it is the path that needs the row of another entity, apart from others in the value that do not.
    private bool LeavesTheRow(NameExpression path)
    {
        var scope = CreateScope([], names: null, new CalledFunctions());
        new PredicateTranslator(scope).ReadWhole(path);

        return scope.Joins.Count > 0;
    }

    private string BeyondTheRow(Expression value)
    {
        var beyond = value
            .DescendantsAndSelf()
            .OfType<NameExpression>()
            .FirstOrDefault(x => x.Segments.Count > 2 && LeavesTheRow(x));

        return beyond is null
            ? $"'{ExpressionText.Shown(value)}' reads another row than the one that 'returning' gives; read it in a query"
            : $"'{beyond.Path}' is not in the row that 'returning' gives, which holds of a reference its key alone, as '{beyond.UpTo(2).Path}'; read it in a query";
    }

    private UnitScope CreateScope(
        List<DiagnosticInfo> diagnostics,
        NameIndex? names,
        CalledFunctions called
    )
    {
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

        return new UnitScope(unit, diagnostics);
    }

    private Expression ValueOf(SelectedMember member) =>
        member.Value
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

    /// <summary>Those of the command, or null where it returns members of the row as they are.</summary>
    public static ReturnedMembers? Of(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        command.Returning is { } returning
        && returning.Members.Any(x => IsPlanned(x, root, entities))
            ? new ReturnedMembers(command, returning.Members, root, module, entities, convention)
            : null;

    /// <summary>Whether a member is read as a <c>select</c> reads it, and not as a column by its name.</summary>
    public static bool IsPlanned(
        SelectedMember member,
        CatalogEntity root,
        EntityCatalog entities
    ) =>
        member.Value is not null
        || IsReference(root.Model, member.Name)
        || entities.Functions.Written.RowMembers.Find(root, member.Name) is not null;

    // Whether the row holds its key.
    private static bool IsReference(EntityModel entity, string member) =>
        entity.References.Any(x => x.Kind == ReferenceKind.Ref && x.Name == member);

    /// <summary>
    /// The value that may be missing and is all the command returns, or null. Where there may be no row, a null of it would not say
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

        var mayBeMissing = Of(command, root, module, entities, convention) is { } planned
            ? planned.Alone() is { CanBeNull: true }
            : root.Model.Properties.Any(x => x.Name == member.Name && x.IsNullable);

        return mayBeMissing ? member : null;
    }
}
