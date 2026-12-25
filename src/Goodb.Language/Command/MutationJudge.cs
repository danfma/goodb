using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>What the rules say of the mutations of one file.</summary>
/// <param name="Mutations">Those that passed, in the order declared.</param>
/// <param name="Diagnostics">What is wrong with the others.</param>
internal sealed record JudgedMutations(
    IReadOnlyList<PlannedMutation> Mutations,
    IReadOnlyList<DiagnosticInfo> Diagnostics
)
{
    public static JudgedMutations Nothing { get; } = new([], []);
}

/// <summary>
/// Holds each mutation of a file to its rules, against the entities of the whole project, and plans the statements of
/// those that pass. A write whose value or filter cannot be honored never runs with another one or with none.
/// </summary>
internal static class MutationJudge
{
    /// <param name="file">The mutations of the file.</param>
    /// <param name="schemas">The schemas of every file, each entity declared once.</param>
    /// <param name="settings">The settings of the project.</param>
    public static JudgedMutations Judge(
        CommandFile file,
        IEnumerable<SchemaModel> schemas,
        GeneratorConfig settings
    )
    {
        var entities = new EntityCatalog(
            schemas,
            settings,
            settings.NamespaceOf(file.FilePath, file.ModuleName)
        );

        var diagnostics = new List<DiagnosticInfo>();
        var mutations = new List<PlannedMutation>();
        var convention = settings.Naming;

        foreach (var command in file.Commands)
        {
            // Its name is reported with the names of the other units; there is no method to write for it.
            if (!GeneratedName.IsIdentifier(Naming.ToPascalCase(command.Name)))
            {
                continue;
            }

            if (entities.Find(command.RootEntity, file.ModuleName) is not { } root)
            {
                diagnostics.Add(
                    entities.Unresolved(command.Name, command.RootEntity, command.RootLocation!)
                );
                continue;
            }

            if (!Validate(command, root, entities, file.FilePath, diagnostics))
            {
                continue;
            }

            if (UntellableReturning(command, root) is { } untellable)
            {
                diagnostics.Add(untellable);
                continue;
            }

            // Validate each `with` binding's command against its (possibly different) entity (FR-021/FR-022).
            var bindingsOk = true;
            foreach (var binding in command.Bindings)
            {
                if (entities.Find(binding.Command.RootEntity, file.ModuleName) is not { } boundRoot)
                {
                    diagnostics.Add(
                        entities.Unresolved(
                            command.Name,
                            binding.Command.RootEntity,
                            binding.Command.RootLocation!
                        )
                    );
                    bindingsOk = false;
                    continue;
                }

                if (binding.Command.Conflict is { IsIgnore: true } ignore)
                {
                    diagnostics.Add(
                        new DiagnosticInfo(
                            DiagnosticDescriptors.IgnoreInBinding,
                            ignore.Location,
                            new EquatableArray<string>([command.Name, binding.Name])
                        )
                    );
                    bindingsOk = false;
                }

                // The binding's name means nothing outside the mutation, so the diagnostics name the mutation.
                var bound = binding.Command with
                {
                    Name = command.Name,
                };

                if (!Validate(bound, boundRoot, entities, file.FilePath, diagnostics))
                {
                    bindingsOk = false;
                }
            }

            var bindingValues = new WithBindingValidator(
                command.Name,
                file.ModuleName,
                entities,
                diagnostics
            );

            if (!bindingsOk || !bindingValues.Validate(command, root))
            {
                continue;
            }

            var statements = Translate(command, file.ModuleName, entities, convention, diagnostics);

            if (statements is null)
            {
                continue;
            }

            mutations.Add(Plan(command, file.ModuleName, entities, convention, statements));
        }

        // The alias is reported where it is declared, and nothing that follows from it is (035).
        return entities.ReachedLackingEntity
            ? JudgedMutations.Nothing
            : new JudgedMutations(mutations, diagnostics);
    }

    private static PlannedMutation Plan(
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

            return new PlannedCommand(
                command,
                root,
                result,
                CommandStatements.Of(command, root, convention, result, translated),
                translated.Binds
            );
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
        List<DiagnosticInfo> diagnostics
    )
    {
        var statements = new Dictionary<CommandModel, TranslatedCommand>(
            ReferenceComparer.Instance
        );
        var bindings = new Dictionary<string, BindingValue?>(System.StringComparer.Ordinal);
        var errorsBefore = ErrorCount(diagnostics);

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
                    convention
                )
                {
                    Bindings = bindings,
                    ReadsRow = command.Kind != CommandKind.Insert,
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
                .Assignments.Select(translator.Translate)
                .OfType<SqlAssignment>()
                .ToList();

            var where = WriteFilter.Translate(command.Filters, scope, terminal.Parameters);

            // Bound after the values of the insert, which the statement writes first.
            var onConflict = TranslateConflictUpdate(command, root, entities, convention, scope);

            statements.Add(
                command,
                new TranslatedCommand(assignments, onConflict, where, scope.Binds)
            );

            if (name is not null)
            {
                bindings[name] = BindingType(command, root);
            }
        }

        return ErrorCount(diagnostics) == errorsBefore ? statements : null;
    }

    // What 'on conflict … update' writes; empty without one.
    private static List<SqlAssignment> TranslateConflictUpdate(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        UnitScope scope
    )
    {
        if (command.Conflict is not { IsIgnore: false } conflict)
        {
            return [];
        }

        // A column alone could be the stored row's or the one the insert proposed.
        scope.QualifiesRoot = true;

        // The insert has no row to read; the update of its conflict reads the stored one.
        scope.ReadsRow = true;

        var translator = new AssignmentTranslator(root, command.Alias, entities, convention, scope);

        return conflict.Assignments.Select(translator.Translate).OfType<SqlAssignment>().ToList();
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
            : null;

    private static bool Validate(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        string filePath,
        List<DiagnosticInfo> diagnostics
    )
    {
        var entity = root.Model;
        var columns = new HashSet<string>(
            entity.Properties.Select(p => p.Name),
            System.StringComparer.Ordinal
        );

        var ok = ValidateValues(command, root, entities, filePath, diagnostics);

        if (command.Conflict is { } conflict)
        {
            var problems = new ConflictClauseValidator(command, conflict, root).Problems();
            diagnostics.AddRange(problems);

            // The values of the 'update' block are assigned as those of an 'update' are.
            var update = command with
            {
                Assignments = conflict.Assignments,
            };

            // The values are checked only once the clause is accepted: its problems are reported first.
            ok &=
                problems.Count == 0
                && ValidateValues(update, root, entities, filePath, diagnostics);
        }

        var overruled = new FilledMemberValidator(command, root).Problems();
        diagnostics.AddRange(overruled);
        ok &= overruled.Count == 0;

        var incomplete = AssignmentListValidator.Problems(command, entity);
        diagnostics.AddRange(incomplete);

        if (incomplete.Count > 0)
        {
            ok = false;
        }

        if (command.Returning is { } returning)
        {
            foreach (var member in returning.Members)
            {
                if (!columns.Contains(member.Name))
                {
                    diagnostics.Add(
                        Diag(
                            DiagnosticDescriptors.UnknownQueryColumn,
                            member.Location!,
                            command.Name,
                            member.Name,
                            entity.Name
                        )
                    );
                    ok = false;
                }
            }
        }

        if (command.Returning is { Kind: ReturningKind.Projection } projected)
        {
            var type = new GeneratedType(
                command.ResultTypeName,
                $"a result member of mutation '{command.Name}'"
            );

            var clashes = GeneratedName
                .Check(
                    type,
                    projected.Members.Select(x => SelectedMembers.Declared(x, "the mutation")),
                    areEntityMembers: true
                )
                .ToList();

            diagnostics.AddRange(clashes);
            ok &= clashes.Count == 0;
        }

        return ok;
    }

    // Each value on its own: the member it goes to, the parameter it comes from and their types.
    private static bool ValidateValues(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        string filePath,
        List<DiagnosticInfo> diagnostics
    )
    {
        var entity = root.Model;
        var ok = true;
        var columns = new HashSet<string>(
            entity.Properties.Select(p => p.Name),
            System.StringComparer.Ordinal
        );
        // FR-020/021: an assignment target may be a value property OR a single reference (`alias.ref = expr`
        // writes the `<ref>_id` FK column).
        var singleRefs = new HashSet<string>(
            entity.References.Where(r => r.Kind == ReferenceKind.Ref).Select(r => r.Name),
            System.StringComparer.Ordinal
        );

        foreach (var assignment in command.Assignments)
        {
            if (!columns.Contains(assignment.Column) && !singleRefs.Contains(assignment.Column))
            {
                diagnostics.Add(
                    Diag(
                        DiagnosticDescriptors.UnknownQueryColumn,
                        assignment.ColumnLocation!,
                        command.Name,
                        assignment.Column,
                        entity.Name
                    )
                );
                ok = false;
            }

            if (
                assignment.Value.Kind == CommandValueKind.Parameter
                && command.Parameters.Any(x => x.Name == assignment.Value.Text && x.IsList)
            )
            {
                diagnostics.Add(
                    Diag(
                        DiagnosticDescriptors.InvalidOperand,
                        assignment.Value.Location,
                        $"'{assignment.Value.Text}' is a list; it is only written after 'in' and 'not in'"
                    )
                );

                ok = false;
            }
        }

        // A reference to an entity that does not exist is the schema's ORM002: there is no key to write.
        if (
            command.Assignments.Any(x =>
                singleRefs.Contains(x.Column)
                && AssignedValueValidator.TypeOf(x.Column, root, entities) is null
            )
        )
        {
            ok = false;
        }

        if (!new AssignedValueValidator(command, root, entities, diagnostics).Validate())
        {
            ok = false;
        }

        return ok;
    }

    // The terminal command alone: the value of a binding is needed, so no row there is a failure and not null.
    private static DiagnosticInfo? UntellableReturning(CommandModel command, CatalogEntity root) =>
        command.Kind != CommandKind.Insert
        && command.MayReturnNoRow
        && command.Returning?.LoneOptionalMember(root.Model) is { } member
            ? new DiagnosticInfo(
                DiagnosticDescriptors.ReturningCannotTellNoRow,
                member.Location,
                new EquatableArray<string>([command.Name, command.Alias, member.Name])
            )
            : null;

    private static DiagnosticInfo Diag(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) => new(descriptor, location, new EquatableArray<string>(args));

    // A unit may bind two identical commands; each keeps its own filter.
    private sealed class ReferenceComparer : IEqualityComparer<CommandModel>
    {
        public static readonly ReferenceComparer Instance = new();

        public bool Equals(CommandModel? x, CommandModel? y) => ReferenceEquals(x, y);

        public int GetHashCode(CommandModel obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
