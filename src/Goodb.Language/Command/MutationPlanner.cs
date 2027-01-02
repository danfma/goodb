using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Plans the statements of a mutation whose commands passed the checks of their members. A value or a filter is typed as
/// it is translated, so what cannot be written is reported here.
/// </summary>
internal static class MutationPlanner
{
    // SQLite joins no more tables than this, and each list is one.
    private const int MostLists = 64;

    /// <summary>The plan, or null after reporting why a value or a filter of the mutation cannot be written.</summary>
    public static PlannedMutation? Plan(
        CommandModel command,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        ConflictTargets targets,
        List<DiagnosticInfo> diagnostics,
        NameIndex? names = null
    )
    {
        var written = WithoutDroppedRows(command);

        return UnitPlanning.Plan(
            diagnostics,
            (called, told) =>
                Plan(written, module, entities, convention, targets, told, called, names)
        );
    }

    private static PlannedMutation? Plan(
        CommandModel command,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        ConflictTargets targets,
        List<DiagnosticInfo> diagnostics,
        CalledFunctions called,
        NameIndex? names
    )
    {
        var nonNegative = new List<QueryParameter>();

        var statements = Translate(
            command,
            module,
            entities,
            convention,
            targets,
            diagnostics,
            called,
            nonNegative,
            names
        );

        if (statements is null || called.AnyWasRefused)
        {
            return null;
        }

        var planned = Planned(command, module, entities, convention, statements);

        var usesSkipLocked =
            command.SkipLocked is not null
            || command.Others.Any(x => x.Command.SkipLocked is not null);

        return planned with
        {
            Unavailable = called.Unavailable,
            NonNegative = nonNegative,
            UsesSkipLocked = usesSkipLocked,
        };
    }

    private static PlannedMutation Planned(
        CommandModel terminal,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        Dictionary<CommandModel, TranslatedCommand> statements
    )
    {
        PlannedCommand Step(CommandModel command, CatalogEntity root, ReturningShape? result)
        {
            var translated = statements[command];
            var ownerKey = CommandStatements.OwnerKeyOf(root, entities, convention, translated);

            var statement = CommandStatements.Of(
                command,
                root,
                entities,
                convention,
                result,
                translated
            );

            return new PlannedCommand(
                command,
                root,
                result,
                statement,
                translated.Binds,
                translated.Omitted
            )
            {
                LeftToTheTable = statement is InsertStatement { LeftColumns: var left }
                    ?
                    [
                        .. translated.Omitted.BySchema.Where(x =>
                            left.Contains(EntityColumns.ValueColumn(x, convention))
                        ),
                    ]
                    : [],
                Collections = translated.Collections,
                OwnerKey = ownerKey,
                ResultColumns = result is null
                    ? 0
                    : CommandStatements
                        .ReturningColumns(result, translated.Returned, root, entities, convention)
                        .Count,
                Returned = translated.Returned,
                Key =
                    result?.Kind == ReturningKind.Key
                        ? EntityKeyProperties.Of(root.Model, entities.KeyOf(root, convention))
                        : null,
                Checks = translated.Checks,
                Kept = CommandStatements.KeepLookupOf(
                    command,
                    root,
                    entities,
                    convention,
                    result,
                    translated
                ),
            };
        }

        PlannedStep StepBesideResult(PrecedingCommand other)
        {
            var root = CommandRoots.Of(other.Command, module, entities)!;
            var result = other.Binding is null ? null : BoundResult(other.Command, root);

            return new PlannedStep(other.Binding, Step(other.Command, root, result));
        }

        var terminalRoot = CommandRoots.Of(terminal, module, entities)!;

        return new PlannedMutation(
            [.. terminal.Preceding.Select(StepBesideResult)],
            Step(terminal, terminalRoot, TerminalResult(terminal))
        )
        {
            Following = [.. terminal.Following.Select(StepBesideResult)],
        };
    }

    // What a command returns that no name holds is dropped, so it asks for no row that it does not have to.
    private static CommandModel WithoutDroppedRows(CommandModel terminal) =>
        terminal.WithOthers(x =>
            x.Binding is null
                ? x with
                {
                    Command = x.Command with { Returning = null, OrderByItem = null },
                }
                : x
        );

    // Without 'returning', every command returns the count of rows that it wrote (081).
    private static ReturningShape? TerminalResult(CommandModel command) => command.Returning;

    // A binding's default shape is the inserted PK (`<Entity>Key`), so that it can be written as a key (086).
    private static ReturningShape? BoundResult(CommandModel command, CatalogEntity root)
    {
        if (
            command.Kind != CommandKind.Insert
            || command.Conflict is { IsFromUpdate: true }
            || command.Returning is not null
        )
        {
            return command.Returning;
        }

        // The check of the bindings refused one without a key.
        return new ReturningShape(ReturningKind.Key, new EquatableArray<SelectedMember>([]));
    }

    // What each command of the unit writes and filters by, or null after reporting why the unit cannot be written:
    // a write whose value or filter cannot be honored never runs with another one or with none.
    private static Dictionary<CommandModel, TranslatedCommand>? Translate(
        CommandModel terminal,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        ConflictTargets targets,
        List<DiagnosticInfo> diagnostics,
        CalledFunctions called,
        List<QueryParameter> nonNegative,
        NameIndex? names
    )
    {
        var statements = new Dictionary<CommandModel, TranslatedCommand>(
            ReferenceComparer.Instance
        );

        var bindings = new Dictionary<string, BindingValue?>(System.StringComparer.Ordinal);
        var errorsBefore = ErrorCount(diagnostics);
        var bindingLocations = BindingLocationsOf(terminal, names);

        var steps = Steps(terminal).ToList();
        var isWhole = true;

        for (var i = 0; i < steps.Count; i++)
        {
            var (name, command, _) = steps[i];
            var root = CommandRoots.Of(command, module, entities)!;

            if (command.Kind == CommandKind.Refresh)
            {
                statements.Add(command, TranslatedCommand.OfNoValues);
                EndBlock(bindings, steps, i, module, entities, convention);

                continue;
            }

            var scope = new UnitScope(
                new UnitContext(
                    terminal.Name,
                    command.Alias,
                    root,
                    terminal.Parameters,
                    entities,
                    convention,
                    module,
                    called
                )
                {
                    Bindings = bindings,
                    ReadsRow = command.Call is null && command.Kind != CommandKind.Insert,
                    WithoutFrom = command.Call is not null,
                    Rows = command.Rows,
                    TakesRecords = true,
                    AliasLocation = command.AliasLocation,
                    BindingLocations = bindingLocations,
                    Names = names,
                },
                diagnostics
            );

            if (command.Call is { } call)
            {
                // Null after reporting why, or where its declaration was refused.
                statements.Add(
                    command,
                    TranslatedCommand.OfNoValues with
                    {
                        Call = scope.Command(call),
                        Binds = scope.Binds,
                    }
                );

                EndBlock(bindings, steps, i, module, entities, convention);

                continue;
            }

            // A bounded update selects its rows in a leading CTE (WHERE, ORDER BY, LIMIT), then assigns in UPDATE SET.
            // Plain updates keep numbering SET before WHERE.
            var translator = new AssignmentTranslator(
                root,
                command.Alias,
                entities,
                convention,
                scope
            );

            var (values, collections, filter, selection) = TranslateStepBody(
                command,
                terminal,
                root,
                entities,
                convention,
                scope,
                translator,
                nonNegative,
                diagnostics
            );

            translator.ReportHalfMissingReferences();

            // A write whose values or filter are not whole is never planned, whether or not something was reported here.
            isWhole &= values is not null && filter is not null;
            var assignments = values ?? [];
            var where = filter ?? [];

            // Bound after the values of the insert, which the statement writes first.
            var conflict = TranslateConflictUpdate(
                command,
                root,
                entities,
                convention,
                scope,
                assignments
            );

            var omitted = InsertOmissions.Of(command, root, entities, convention);

            var fromSession = SchemaFill.OfSession(omitted, root, convention, scope);
            var fromCalls = SchemaFill.OfCalls(omitted, root, entities, convention, scope);

            var positions = SchemaFill
                // A member that the schema fills may be one that the owner of the row shares.
                .OfPositions(
                    omitted,
                    root,
                    entities,
                    convention,
                    [
                        .. assignments,
                        .. SchemaFill.OfInsert(omitted, convention),
                        .. fromSession,
                        .. fromCalls,
                    ],
                    command.Rows is not null
                )
                .ToList();

            var conflictKey = command.Conflict is { } clause
                ? CommandStatements.ConflictKey(clause, root, entities, convention)
                : [];

            // Compared last, so that what only a comparison binds is numbered after everything else.
            var shared = new SharedPartComparisons(scope);

            var filled = SchemaFill
                .OfInsert(omitted, convention)
                .Concat(fromSession)
                .Concat(fromCalls)
                .Concat(positions)
                .ToList();

            var written = shared.Apply(
                assignments,
                filled,
                translator.Claims,
                command.Kind == CommandKind.Insert
                    ? null
                    : new StoredRow(Alias: null, FixedColumns.ByFilter(where, command.Alias))
            );

            var overwritten = shared.Apply(
                conflict.Assignments,
                filled: [],
                conflict.Claims,
                new StoredRow(
                    command.Alias,
                    FixedColumns.ByConflictKey(conflictKey, assignments.Concat(filled), scope)
                )
            );

            var translated = new TranslatedCommand(
                written,
                overwritten,
                where,
                scope.Binds,
                filled,
                omitted,
                shared.Checks,
                conflictKey
            )
            {
                Collections = collections,
                KnownColumns =
                [
                    .. omitted
                        .ByPosition.SelectMany(x =>
                            entities.ColumnsOf(root, x.Position.Owner, convention)
                        )
                        .Select(x => x.Column),
                    .. translator.Claims.Select(x => x.Column),
                ],
                Rows = scope.InsertedRows,
                Target = command.Conflict is { IsForAnyKey: false } named
                    ? targets.Accepted(named, root)
                    : null,
                ConflictCondition = conflict.Condition,
                Selection = selection,
                Returned = Returned(command, root, module, entities, convention, names),
            };

            ReportUnwritableList(command, translated, diagnostics);

            if (command.One is { } one && isWhole)
            {
                var proof = new OneRowProof(entities, convention, scope.Binds, []);

                var several = proof.OfWrite(
                    new ReadRow(command.Alias, root),
                    where,
                    selection?.Take,
                    takesPage: command.Kind == CommandKind.Update
                );

                if (several is not null)
                {
                    diagnostics.Add(several.At(one, $"Mutation '{terminal.Name}'"));
                }
            }

            statements.Add(command, translated);

            if (name is not null)
            {
                if (!steps[i].NamesItsBlock)
                {
                    bindings[name] = BindingType(command, root, module, entities, convention);
                }

                if (bindingLocations is not null)
                {
                    names?.Describe(
                        bindingLocations[name],
                        TypeOfResult(command, root, module, entities, convention)
                    );
                }
            }

            EndBlock(bindings, steps, i, module, entities, convention);
        }

        return isWhole && ErrorCount(diagnostics) == errorsBefore ? statements : null;
    }

    // The judge found them in the row; here the names in them are told.
    private static ReturnedRow? Returned(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        NameIndex? names
    )
    {
        if (ReturnedMembers.Of(command, root, module, entities, convention) is not { } members)
        {
            return null;
        }

        if (names is not null)
        {
            members.TellNames(names);
        }

        return members.Plan();
    }

    // What only the values that were read tell of an insert from a list.
    private static void ReportUnwritableList(
        CommandModel command,
        TranslatedCommand translated,
        List<DiagnosticInfo> diagnostics
    )
    {
        // What is left out of the insert may be the member of the item.
        if (command.Rows is not { } rows || command.LeavesAssignmentsOut)
        {
            return;
        }

        var problem = translated.Rows switch
        {
            null =>
                $"no value of the insert is a member of '{rows.Variable}', so the list says nothing of the rows",
            { Binds.Count: > MostLists } =>
                $"it writes {translated.Rows.Binds.Count} values of '{rows.Variable}', and a database joins at most {MostLists} lists",
            _ => null,
        };

        if (problem is not null)
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.UnsupportedListInsert,
                    rows.VariableLocation,
                    new EquatableArray<string>([problem])
                )
            );
        }
    }

    private static ReferenceModel? TableCollectionOf(CatalogEntity root, Assignment assignment) =>
        root.Model.PlaceOf(assignment.Column) == CollectionStorage.Table
            ? root.Model.References.First(x => x.Name == assignment.Column)
            : null;

    private static List<CollectionWrite> TranslateCollections(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        UnitScope scope
    )
    {
        var translator = new TableCollectionTranslator(root, command, entities, convention, scope);

        var writes = new List<CollectionWrite>();

        foreach (var assignment in command.Assignments)
        {
            if (TableCollectionOf(root, assignment) is not { } collection)
            {
                continue;
            }

            // One statement writes the rows of a list, and items take statements of their own.
            if (command.Rows is not null)
            {
                scope.Report(
                    DiagnosticDescriptors.UnsupportedListInsert,
                    assignment.Location,
                    $"'{assignment.Column}' is a collection with a table, which an insert from a list does not write"
                );

                continue;
            }

            if (command.Take is not null)
            {
                scope.Report(
                    DiagnosticDescriptors.UpdateTakeWithCollectionTable,
                    assignment.Location,
                    scope.Unit.Name,
                    assignment.Column
                );

                continue;
            }

            // Which rows the items are of is not known before the conflict is met.
            if (command.Conflict is not null)
            {
                scope.Invalid(
                    assignment.Location,
                    $"'{assignment.Column}' has a table of its own, and is not written by an insert with 'matched by' or 'else'"
                );
            }
            else if (translator.Translate(collection, assignment) is { } write)
            {
                writes.Add(write);
            }
        }

        return writes;
    }

    // A bounded update selects its rows in a leading CTE (WHERE, ORDER BY, LIMIT), then assigns in UPDATE SET.
    // Plain updates keep numbering SET before WHERE.
    private static (
        List<SqlAssignment>? Assignments,
        List<CollectionWrite> Collections,
        IReadOnlyList<SqlExpr>? Where,
        TranslatedUpdateSelection? Selection
    ) TranslateStepBody(
        CommandModel command,
        CommandModel terminal,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        UnitScope scope,
        AssignmentTranslator translator,
        List<QueryParameter> nonNegative,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (command.Take is { } takeBound)
        {
            var where = WriteFilter.Translate(
                command,
                terminal,
                scope,
                nonNegative,
                diagnostics,
                qualifyRoot: true
            );

            var selection = TranslateUpdateSelection(
                command,
                terminal,
                takeBound,
                where ?? [],
                scope,
                nonNegative,
                diagnostics
            );

            // The rows are chosen in a query of their own, so what the 'where' joined is not there for a value (112).
            scope.Joins = [];
            var assignments = TranslateValues();

            var collections = TranslateCollections(command, root, entities, convention, scope);

            return (assignments, collections, where, selection);
        }

        var plainAssignments = TranslateValues();

        var plainCollections = TranslateCollections(command, root, entities, convention, scope);

        var plainWhere = WriteFilter.Translate(command, terminal, scope, nonNegative, diagnostics);

        return (plainAssignments, plainCollections, plainWhere, null);

        List<SqlAssignment>? TranslateValues() =>
            WriteAssignments.Translate(
                command,
                terminal,
                [.. command.Assignments.Where(x => TableCollectionOf(root, x) is null)],
                scope,
                translator,
                nonNegative,
                diagnostics
            );
    }

    private static TranslatedUpdateSelection? TranslateUpdateSelection(
        CommandModel command,
        CommandModel terminal,
        PageBound takeBound,
        IReadOnlyList<SqlExpr> where,
        UnitScope scope,
        List<QueryParameter> nonNegative,
        List<DiagnosticInfo> diagnostics
    )
    {
        var orderBy = new List<SqlOrderExpr>();
        var orderJoins = new List<SqlJoin>();

        if (command.OrderBy.Count > 0)
        {
            var previousJoins = scope.Joins;
            scope.Joins = orderJoins;
            scope.QualifiesRoot = true;

            orderBy.AddRange(
                RowSelectionClauses.TranslateOrderBy(
                    terminal.Name,
                    command.OrderBy,
                    scope,
                    diagnostics
                )
            );

            scope.QualifiesRoot = false;
            scope.Joins = previousJoins;
        }

        var take = RowSelectionClauses.TranslateBound(
            takeBound,
            "take",
            scope,
            [.. terminal.Parameters],
            [],
            nonNegative,
            diagnostics
        );

        return take is null
            ? null
            : new TranslatedUpdateSelection(PresentKeys.Judged(orderBy, where), orderJoins, take);
    }

    // A name of inside a block is not known after it, and the one that binds the block is known from there on.
    private static void EndBlock(
        Dictionary<string, BindingValue?> bindings,
        List<PrecedingCommand> steps,
        int last,
        string module,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        var block = steps[last].Command.Block;

        if (block is null || (last + 1 < steps.Count && steps[last + 1].Command.Block == block))
        {
            return;
        }

        foreach (var step in steps.Take(last + 1).Where(x => x.Command.Block == block))
        {
            if (step.Binding is not { } name)
            {
                continue;
            }

            if (step.NamesItsBlock)
            {
                bindings[name] = BindingType(
                    step.Command,
                    CommandRoots.Of(step.Command, module, entities)!,
                    module,
                    entities,
                    convention
                );
            }
            else
            {
                bindings.Remove(name);
            }
        }
    }

    // What a binding holds, as GoodbQL names it. One that holds no value was refused before the plan (ORM045).
    private static string TypeOfResult(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        var value = BoundValue.Of(command, root, module, entities, convention)!;

        return value.IsNullable ? value.TypeName + "?" : value.TypeName;
    }

    // Where each 'with' is declared, which only an index of names asks. A name declared twice (ORM130) is planned too.
    private static Dictionary<string, LocationInfo>? BindingLocationsOf(
        CommandModel terminal,
        NameIndex? names
    )
    {
        if (names is null)
        {
            return null;
        }

        var locations = new Dictionary<string, LocationInfo>(System.StringComparer.Ordinal);

        foreach (var preceding in terminal.Others)
        {
            if (preceding.Binding is { } name)
            {
                locations[name] = preceding.NameLocation!;
            }
        }

        return locations;
    }

    // What 'else update' writes and its optional 'if' condition; empty without one.
    private static (
        IReadOnlyList<SqlAssignment> Assignments,
        IReadOnlyList<SharedPartClaim> Claims,
        SqlExpr? Condition
    ) TranslateConflictUpdate(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        UnitScope scope,
        IReadOnlyList<SqlAssignment> written
    )
    {
        if (command.Conflict is not { IsUpdate: true } conflict)
        {
            return ([], [], null);
        }

        // A column alone could be the stored row's or the one the insert proposed.
        scope.QualifiesRoot = true;

        // The insert has no row to read; the update of its conflict reads the stored one.
        scope.ReadsRow = true;

        if (command.Rows is not null)
        {
            scope.Proposed = ProposedColumns(
                written,
                CommandStatements.ColumnsOfTheTable(root, entities, convention),
                scope
            );
        }

        var translator = new AssignmentTranslator(root, command.Alias, entities, convention, scope);

        var assignments = conflict.Assignments.SelectMany(translator.Translate).ToList();
        translator.ReportHalfMissingReferences();

        var condition = conflict.UpdateCondition is { } updateCondition
            ? TranslateConflictCondition(command, conflict, updateCondition, scope)
            : null;

        scope.Proposed = null;

        return (assignments, translator.Claims, condition);
    }

    // Translates 'if' in 'else update' (083 FR-011): only row members, parameters, list item members, session values,
    // and literals; no other entity, subquery, or aggregate (ORM093); must read the stored row (ORM594).
    private static SqlExpr? TranslateConflictCondition(
        CommandModel command,
        ConflictClause conflict,
        Expression condition,
        UnitScope scope
    )
    {
        var subquery = condition.DescendantsAndSelf().OfType<SubqueryExpression>().FirstOrDefault();

        if (subquery is not null)
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedUpsert,
                subquery.Location,
                $"Mutation '{command.Name}': 'if' in 'else update' cannot contain a subquery"
            );

            return null;
        }

        var aggregate = condition
            .DescendantsAndSelf()
            .OfType<AggregateCallExpression>()
            .FirstOrDefault(scope.IsRowAggregate);

        if (aggregate is not null)
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedUpsert,
                aggregate.Location,
                $"Mutation '{command.Name}': 'if' in 'else update' cannot contain an aggregate"
            );

            return null;
        }

        if (scope.Navigates(condition))
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedUpsert,
                condition.Location,
                $"Mutation '{command.Name}': 'if' in 'else update' cannot read another entity"
            );

            return null;
        }

        var errorsBefore = scope.Errors;
        var joinsBefore = scope.Joins.Count;
        var translated = new PredicateTranslator(scope).Condition(condition);

        if (scope.Joins.Count > joinsBefore)
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedUpsert,
                condition.Location,
                $"Mutation '{command.Name}': 'if' in 'else update' cannot read another entity"
            );

            return null;
        }

        if (scope.Errors == errorsBefore && !scope.ReadsAnyRow(condition))
        {
            scope.Report(
                DiagnosticDescriptors.InvalidConditionalConflict,
                conflict.UpdateConditionLocation ?? condition.Location,
                command.Name,
                "'if' in 'else update' must read a member of the stored row"
            );

            return null;
        }

        return translated;
    }

    // The columns that the insert assigns a member of the item as it is, which the update of its conflict reads from the
    // row that was proposed. By the path of the value, as the lists are named. A column of another type holds another
    // value, as a 'Float' does of an 'Int', so it is not read; of several, one of the very type in the database comes first.
    private static Dictionary<string, ColumnExpr> ProposedColumns(
        IReadOnlyList<SqlAssignment> written,
        IReadOnlyList<ColumnExpr> columns,
        UnitScope scope
    )
    {
        var proposed = new Dictionary<string, ColumnExpr>(System.StringComparer.Ordinal);

        foreach (var assignment in written)
        {
            if (
                assignment.Value is not ComputedValue { Expr: RowValueExpr value }
                || columns.FirstOrDefault(x => x.Column == assignment.Column) is not { } column
                || column.Type != value.Stored.Value
            )
            {
                continue;
            }

            var path = scope.PathOfRowColumn(value.Column);

            if (!proposed.ContainsKey(path) || column.Stored == value.Stored)
            {
                proposed[path] = column with { Alias = "excluded" };
            }
        }

        return proposed;
    }

    private static int ErrorCount(List<DiagnosticInfo> diagnostics) =>
        diagnostics.Count(x => x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);

    private static IEnumerable<PrecedingCommand> Steps(CommandModel terminal) =>
        terminal
            .Preceding.Append(new PrecedingCommand(Binding: null, terminal))
            .Concat(terminal.Following);

    // The type of the value a 'with' binding holds, or null when it holds a row or a projection.
    private static BindingValue? BindingType(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        BoundValue.Of(command, root, module, entities, convention) is { } value
            ? new BindingValue(GoodbType.From(value.DslType), value.IsNullable)
            {
                CSharp = value.CSharp,
                Scalar = value.Scalar,
                KeyOf = value.KeyOf,
                Alias = command.Alias,
                Entity = value.KeyOf,
            }
            : null;

    // A unit may bind two identical commands; each keeps its own filter.
    private sealed class ReferenceComparer : IEqualityComparer<CommandModel>
    {
        public static readonly ReferenceComparer Instance = new();

        public bool Equals(CommandModel? x, CommandModel? y) => ReferenceEquals(x, y);

        public int GetHashCode(CommandModel obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
