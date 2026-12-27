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
    /// <summary>The plan, or null after reporting why a value or a filter of the mutation cannot be written.</summary>
    public static PlannedMutation? Plan(
        CommandModel command,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics,
        NameIndex? names = null
    )
    {
        var called = new CalledFunctions();

        var statements = Translate(
            command,
            module,
            entities,
            convention,
            diagnostics,
            called,
            names
        );

        if (statements is null || called.AnyWasRefused)
        {
            return null;
        }

        var planned = Planned(command, module, entities, convention, statements);

        return planned with
        {
            Unavailable = called.Unavailable,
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

            return new PlannedCommand(
                command,
                root,
                result,
                CommandStatements.Of(command, root, entities, convention, result, translated),
                translated.Binds,
                translated.Omitted
            )
            {
                Collections = translated.Collections,
                OwnerKey = ownerKey,
                ResultColumns = result is null
                    ? 0
                    : CommandStatements.ReturningColumns(result, root, entities, convention).Count,
                Key =
                    result?.Kind == ReturningKind.Key
                        ? EntityKeyProperties.Of(root.Model, entities.KeyOf(root, convention))
                        : null,
                Checks = translated.Checks,
            };
        }

        var bindings = terminal
            .Bindings.Select(x =>
            {
                var root = entities.Find(x.Command.RootEntity, module)!;

                return new PlannedBinding(
                    x.Name,
                    Step(x.Command, root, BoundResult(x.Command, root))
                );
            })
            .ToList();

        var terminalRoot = entities.Find(terminal.RootEntity, module)!;

        return new PlannedMutation(
            bindings,
            Step(terminal, terminalRoot, TerminalResult(terminal))
        );
    }

    // An insert returns a row, the whole one unless another shape is written; an update or a delete returns rows only
    // where one is, and else their count.
    private static ReturningShape? TerminalResult(CommandModel command) =>
        command.Kind != CommandKind.Insert
            ? command.Returning
            : command.Returning
                ?? new ReturningShape(ReturningKind.Entity, new EquatableArray<SelectedMember>([]));

    // A binding's default shape is the inserted PK (a scalar), so that it can be written as a key.
    private static ReturningShape? BoundResult(CommandModel command, CatalogEntity root)
    {
        if (command.Kind != CommandKind.Insert || command.Returning is not null)
        {
            return command.Returning;
        }

        if (root.HasCompositeKey)
        {
            return new ReturningShape(ReturningKind.Key, new EquatableArray<SelectedMember>([]));
        }

        // The check of the bindings refused one without a key.
        var key = root.Key!;

        return new ReturningShape(
            ReturningKind.Scalar,
            new EquatableArray<SelectedMember>([new(key.Name, key.NameLocation)])
        );
    }

    // What each command of the unit writes and filters by, or null after reporting why the unit cannot be written:
    // a write whose value or filter cannot be honored never runs with another one or with none.
    private static Dictionary<CommandModel, TranslatedCommand>? Translate(
        CommandModel terminal,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics,
        CalledFunctions called,
        NameIndex? names
    )
    {
        var statements = new Dictionary<CommandModel, TranslatedCommand>(
            ReferenceComparer.Instance
        );

        var bindings = new Dictionary<string, BindingValue?>(System.StringComparer.Ordinal);
        var errorsBefore = ErrorCount(diagnostics);
        var bindingLocations = BindingLocationsOf(terminal, names);

        foreach (var (name, command) in Steps(terminal))
        {
            var root = entities.Find(command.RootEntity, module)!;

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
                    ReadsRow = command.Kind != CommandKind.Insert,
                    AliasLocation = command.AliasLocation,
                    BindingLocations = bindingLocations,
                    Names = names,
                },
                diagnostics
            );

            // An UPDATE numbers its assignments first.
            var translator = new AssignmentTranslator(
                root,
                command.Alias,
                entities,
                convention,
                scope
            );

            var assignments = command
                .Assignments.Where(x => TableCollectionOf(root, x) is null)
                .SelectMany(translator.Translate)
                .ToList();

            var collections = TranslateCollections(command, root, entities, convention, scope);

            var where = WriteFilter.Translate(
                command.Filters,
                scope,
                [.. terminal.DeclaredParameters]
            );

            // Bound after the values of the insert, which the statement writes first.
            var conflict = TranslateConflictUpdate(command, root, entities, convention, scope);

            var omitted = InsertOmissions.Of(command, root.Model, entities.PositionsOf(root));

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
                    ]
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
                    FixedColumns.ByConflictKey(conflictKey, assignments.Concat(filled))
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
            };

            statements.Add(command, translated);

            if (name is not null)
            {
                bindings[name] = BindingType(command, root);

                if (bindingLocations is not null)
                {
                    names?.Describe(bindingLocations[name], TypeOfResult(command, root));
                }
            }
        }

        return ErrorCount(diagnostics) == errorsBefore ? statements : null;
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

            // Which rows the items are of is not known before the conflict is met.
            if (command.Conflict is not null)
            {
                scope.Invalid(
                    assignment.Location,
                    $"'{assignment.Column}' has a table of its own, and is not written by an insert with 'on conflict'"
                );
            }
            else if (translator.Translate(collection, assignment) is { } write)
            {
                writes.Add(write);
            }
        }

        return writes;
    }

    // What a binding holds, as GoodbQL names it.
    private static string TypeOfResult(CommandModel command, CatalogEntity root)
    {
        if (BoundValue.Of(command, root) is { } value)
        {
            return Optional(value.TypeName, value.IsNullable);
        }

        if (command.Returning is not { Kind: ReturningKind.Projection } returning)
        {
            return root.Model.Name;
        }

        var members = returning.Members.Select(x =>
        {
            var member = root.Model.Properties.First(p => p.Name == x.Name);

            return $"{x.Name}: {Optional(member.TypeName, member.IsNullable)}";
        });

        return "{ " + string.Join(", ", members) + " }";
    }

    private static string Optional(string type, bool isNullable) => isNullable ? type + "?" : type;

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

        foreach (var binding in terminal.Bindings)
        {
            locations[binding.Name] = binding.NameLocation!;
        }

        return locations;
    }

    // What 'on conflict … update' writes; empty without one.
    private static (
        IReadOnlyList<SqlAssignment> Assignments,
        IReadOnlyList<SharedPartClaim> Claims
    ) TranslateConflictUpdate(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        UnitScope scope
    )
    {
        if (command.Conflict is not { IsIgnore: false } conflict)
        {
            return ([], []);
        }

        // A column alone could be the stored row's or the one the insert proposed.
        scope.QualifiesRoot = true;

        // The insert has no row to read; the update of its conflict reads the stored one.
        scope.ReadsRow = true;

        var translator = new AssignmentTranslator(root, command.Alias, entities, convention, scope);

        var assignments = conflict.Assignments.SelectMany(translator.Translate).ToList();

        return (assignments, translator.Claims);
    }

    private static int ErrorCount(List<DiagnosticInfo> diagnostics) =>
        diagnostics.Count(x => x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);

    private static IEnumerable<(string? Name, CommandModel Command)> Steps(CommandModel terminal) =>
        terminal
            .Bindings.Select(x => ((string?)x.Name, x.Command))
            .Concat([((string?)null, terminal)]);

    // The type of the value a 'with' binding holds, or null when it holds a row or a projection.
    private static BindingValue? BindingType(CommandModel command, CatalogEntity root) =>
        BoundValue.Of(command, root) is { } value
            ? new BindingValue(GoodbType.From(value.DslType), value.IsNullable)
            {
                CSharp = value.CSharp,
                Entity =
                    value.KeyOf is { HasCompositeKey: true } keyed
                    && value.DslType == keyed.Model.Name
                        ? keyed
                        : null,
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
