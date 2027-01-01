using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Units;

namespace Goodb.SourceGeneration.Command;

/// <summary>What the rules say of the mutations of one file.</summary>
/// <param name="Mutations">Those that passed, in the order declared.</param>
/// <param name="Diagnostics">What is wrong with the others.</param>
/// <param name="ReachesLackingEntity">
/// Whether a mutation reaches an entity that lacks members (035); it has no plan here and nothing is said of it.
/// </param>
internal sealed record JudgedMutations(
    IReadOnlyList<PlannedMutation> Mutations,
    IReadOnlyList<DiagnosticInfo> Diagnostics,
    bool ReachesLackingEntity
)
{
    public static JudgedMutations Nothing { get; } = new([], [], ReachesLackingEntity: false);
}

/// <summary>
/// Holds each mutation of a file to its rules, against the entities of the whole project, and plans the statements of
/// those that pass. A write whose value or filter cannot be honored never runs with another one or with none.
/// </summary>
internal static class MutationJudge
{
    /// <param name="file">The mutations of the file.</param>
    /// <param name="project">The entities of the project.</param>
    /// <param name="cancellationToken">Looked at before each unit.</param>
    public static JudgedMutations Judge(
        CommandFile file,
        ProjectEntities project,
        CancellationToken cancellationToken = default
    ) => Judge(file, project, names: null, cancellationToken);

    /// <summary>
    /// As the other overload, and tells <paramref name="names"/> what the names of the units name, as far as they are
    /// resolved.
    /// </summary>
    public static JudgedMutations Judge(
        CommandFile file,
        ProjectEntities project,
        NameIndex? names,
        CancellationToken cancellationToken
    )
    {
        var settings = project.Settings;

        var entities = new EntityCatalog(
            project,
            settings.NamespaceOf(file.FilePath, file.ModuleName)
        );

        var verdicts = UnitJudging.JudgeEach<CommandModel, PlannedMutation>(
            file.Commands,
            entities,
            // A plan of what is left of a unit would be of another statement than the one written.
            x => new UnitSubject(
                x.Name,
                x.RootEntity,
                x.RootLocation!,
                x.Unfinished,
                IsWhole: !x.WritesLessThanWritten
            ),
            (command, diagnostics) =>
            {
                if (CommandRoots.Of(command, file.ModuleName, entities) is { } root)
                {
                    return Plan(
                        command,
                        root,
                        file.ModuleName,
                        entities,
                        settings,
                        diagnostics,
                        names
                    );
                }

                diagnostics.Add(
                    entities.Unresolved(command.Name, command.RootEntity, command.RootLocation!)
                );

                return null;
            },
            cancellationToken
        );

        return new JudgedMutations(
            verdicts.Passed,
            verdicts.Diagnostics,
            verdicts.ReachesLackingEntity
        );
    }

    // The plan of the mutation, or null after reporting why there is none.
    private static PlannedMutation? Plan(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        ProjectSettings settings,
        List<DiagnosticInfo> diagnostics,
        NameIndex? names
    )
    {
        var convention = settings.Naming;
        var written = WrittenViews(command, root, module, entities)
            .Concat(RefreshRules.Problems(command, module, entities))
            .Concat(CallRules.Problems(command, module, entities))
            .ToList();

        if (written.Count > 0)
        {
            diagnostics.AddRange(written);

            return null;
        }

        var misplaced = RecordParameterRules.Problems(command);

        if (misplaced.Count > 0)
        {
            diagnostics.AddRange(misplaced);

            return null;
        }

        if (
            KeyParameters.Typed(command.Parameters, module, entities, diagnostics)
            is not { } parameters
        )
        {
            return null;
        }

        command = command.WithOthers(x =>
            x with
            {
                Command = x.Command with { Parameters = parameters },
            }
        ) with
        {
            Parameters = parameters,
        };

        var found = new List<DiagnosticInfo>();
        var expandedOk = true;

        command = SameAssignmentExpander.Expand(
            command,
            root,
            entities,
            convention,
            found,
            out var terminalExpandedOk
        );

        expandedOk &= terminalExpandedOk;

        command = command.WithOthers(item =>
        {
            if (CommandRoots.Of(item.Command, module, entities) is not { } boundRoot)
            {
                return item;
            }

            var expanded = SameAssignmentExpander.Expand(
                item.Command with
                {
                    Name = command.Name,
                },
                boundRoot,
                entities,
                convention,
                found,
                out var stepExpandedOk
            );

            expandedOk &= stepExpandedOk;

            return item with
            {
                Command = expanded with { Name = item.Command.Name },
            };
        });

        var targets = new ConflictTargets(command.Name, entities, convention);

        var isRight = ValidateStatements(
            command,
            root,
            module,
            entities,
            convention,
            settings.RunsOnSqliteAlone,
            targets,
            found
        );

        diagnostics.AddRange(InOrderOfTheText(command, found));

        var planned =
            isRight && expandedOk
                ? MutationPlanner.Plan(
                    command,
                    module,
                    entities,
                    convention,
                    targets,
                    diagnostics,
                    names
                )
                : null;

        if (
            planned is not null
            && !command.WritesLessThanWritten
            && PartialWriteWarning.Of(planned, settings.RunsOnSqliteAlone) is { } partialWrite
        )
        {
            diagnostics.Add(partialWrite);
        }

        if (
            planned is not null
            && command.NameLocation is { } declared
            && names?.Describes(declared.FilePath) == true
        )
        {
            names.Describe(declared, UnitSignature.Of(planned));
        }

        return planned;
    }

    // A view is read and never written (099), by none of the statements of the mutation.
    private static IEnumerable<DiagnosticInfo> WrittenViews(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities
    ) =>
        command
            .Others.Select(x => x.Command)
            .Where(x => !x.GivesNothing)
            .Select(x => (Entity: entities.Find(x.RootEntity, module), Location: x.RootLocation))
            .Concat(
                command.GivesNothing
                    ? []
                    : [(Entity: (CatalogEntity?)root, Location: command.RootLocation)]
            )
            .Where(x => x.Entity?.Model.IsView == true)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.ViewIsNoTable,
                x.Location,
                new EquatableArray<string>([NeverWritten(x.Entity!.Model)])
            ));

    /// <summary>What refuses a statement over <paramref name="view"/>.</summary>
    /// <remarks>
    /// What another project makes is not said to be written there: an external view, and a view of nothing else, reads no
    /// entity that is known.
    /// </remarks>
    public static string NeverWritten(EntityModel view)
    {
        var said =
            $"'{view.Name}' is {(view.IsExternal ? "an external view" : "a view")}, which is read and never written";

        return view.View!.Reads.Count == 0
            ? said
            : $"{said}; write to the entities that it reads: {string.Join(", ", view.View.Reads)}";
    }

    // Each statement is held to its own rules, whatever is wrong with another. What the bindings hold is judged once all
    // of them are accepted, and where the main statement writes it once that is accepted too.
    private static bool ValidateStatements(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        bool runsOnSqliteAlone,
        ConflictTargets targets,
        List<DiagnosticInfo> diagnostics
    )
    {
        var mainOk = Validate(
            command,
            root,
            module,
            entities,
            convention,
            runsOnSqliteAlone,
            targets,
            diagnostics
        );

        if (
            mainOk
            && new ReturningValidator(
                command,
                root,
                entities.Functions.Written.RowMembers
            ).Untellable()
                is { } untellable
        )
        {
            diagnostics.Add(untellable);
            mainOk = false;
        }

        var bindingsOk = ValidateBindings(
            command,
            module,
            entities,
            convention,
            runsOnSqliteAlone,
            targets,
            diagnostics
        );

        // What a refused binding holds is not known, so nothing is said of where it is assigned.
        if (!bindingsOk)
        {
            return false;
        }

        var bindingValues = new WithBindingValidator(
            command.Name,
            module,
            entities,
            convention,
            targets,
            diagnostics
        );
        var valuesOk = bindingValues.ValidateInBindings(command);

        if (!mainOk)
        {
            return false;
        }

        var mainValuesOk = bindingValues.ValidateInMain(command, root);

        return bindingValues.ValidateAfterMain(command) && mainValuesOk && valuesOk;
    }

    // The bindings are written before the main statement, and judged after it. A mutation of one statement keeps the order
    // of the rules.
    private static IEnumerable<DiagnosticInfo> InOrderOfTheText(
        CommandModel command,
        List<DiagnosticInfo> found
    ) => !command.Others.Any() ? found : found.OrderBy(x => x.Location?.TextSpan.Start ?? 0);

    // Each `with` binding's command against its (possibly different) entity (FR-021/FR-022).
    private static bool ValidateBindings(
        CommandModel command,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        bool runsOnSqliteAlone,
        ConflictTargets targets,
        List<DiagnosticInfo> diagnostics
    )
    {
        var bindingsOk = true;

        foreach (var preceding in command.Others)
        {
            if (CommandRoots.Of(preceding.Command, module, entities) is not { } boundRoot)
            {
                diagnostics.Add(
                    entities.Unresolved(
                        command.Name,
                        preceding.Command.RootEntity,
                        preceding.Command.RootLocation!
                    )
                );

                bindingsOk = false;
                continue;
            }

            if (
                preceding is { Binding: { } binding, Command.Conflict: { MayDiscard: true } ignore }
            )
            {
                diagnostics.Add(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.IgnoreInBinding,
                        ignore.Location,
                        new EquatableArray<string>([command.Name, binding])
                    )
                );

                bindingsOk = false;
            }

            // The name of a binding means nothing outside the mutation, so the diagnostics name the mutation.
            var bound = preceding.Command with
            {
                Name = command.Name,
            };

            if (
                !Validate(
                    bound,
                    boundRoot,
                    module,
                    entities,
                    convention,
                    runsOnSqliteAlone,
                    targets,
                    diagnostics,
                    isBound: preceding.Binding is not null,
                    isPreceding: true
                )
            )
            {
                bindingsOk = false;
            }
        }

        return bindingsOk;
    }

    private static bool Validate(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        bool runsOnSqliteAlone,
        ConflictTargets targets,
        List<DiagnosticInfo> diagnostics,
        bool isBound = false,
        bool isPreceding = false
    )
    {
        // It has a name alone, which RefreshRules judged, or a call, whose arguments are held as they are translated.
        if (command.GivesNothing)
        {
            return true;
        }

        var ownAssignments = new EquatableArray<Assignment>([
            .. command.Assignments.Where(x => !x.IsCopied),
        ]);

        var ok = ValidateValues(
            command with
            {
                Assignments = ownAssignments,
            },
            root,
            entities,
            diagnostics
        );

        ok &= ValidateUpdateSelection(
            command,
            root,
            entities,
            convention,
            runsOnSqliteAlone,
            diagnostics
        );

        ok &= ValidateConflict(
            command,
            root,
            module,
            entities,
            convention,
            targets,
            diagnostics,
            isBound,
            isPreceding
        );

        var overruled = new FilledMemberValidator(command, root, entities, convention).Problems();
        diagnostics.AddRange(overruled);
        ok &= overruled.Count == 0;

        var incomplete = AssignmentListValidator.Problems(command, root, entities, convention);

        diagnostics.AddRange(incomplete);
        ok &= incomplete.Count == 0;

        var unreturnable = new ReturningValidator(
            command,
            root,
            entities.Functions.Written.RowMembers
        ).Problems();

        diagnostics.AddRange(unreturnable);

        return unreturnable.Count == 0 && ok;
    }

    private static bool ValidateUpdateSelection(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        bool runsOnSqliteAlone,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (command.Take is not { } take)
        {
            return true;
        }

        var ok = true;
        var key = entities.KeyOf(root, convention);

        if (key.Problem != KeyProblem.None || key.Columns.Count == 0)
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.UpdateTakeWithoutPrimaryKey,
                    take.Location,
                    new EquatableArray<string>([command.Name, root.Model.Name])
                )
            );

            ok = false;
        }

        if (command.SkipLocked is { } skipLocked && runsOnSqliteAlone)
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.UpdateSkipLockedOnSqlite,
                    skipLocked,
                    new EquatableArray<string>([command.Name])
                )
            );

            ok = false;
        }

        return ok;
    }

    // What 'on conflict' says, and the values of its 'update' block, which are assigned as those of an 'update' are.
    private static bool ValidateConflict(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        ConflictTargets targets,
        List<DiagnosticInfo> diagnostics,
        bool isBound,
        bool isPreceding
    )
    {
        if (command.Conflict is not { } conflict)
        {
            return true;
        }

        var clause = new ConflictClauseValidator(
            command,
            conflict,
            root,
            entities,
            convention,
            module,
            targets,
            isBound,
            isPreceding
        );

        var problems = clause.Problems();
        diagnostics.AddRange(problems);

        var ownAssignments = new EquatableArray<Assignment>([
            .. conflict.Assignments.Where(x => !x.IsCopied),
        ]);

        var update = command with { Assignments = ownAssignments };

        // The values are checked only once the clause is accepted: its problems are reported first.
        return problems.Count == 0
            && !clause.NamesNothing()
            && ValidateValues(update, root, entities, diagnostics);
    }

    // Each value on its own: the member it goes to, the parameter it comes from and their types.
    private static bool ValidateValues(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        List<DiagnosticInfo> diagnostics
    )
    {
        var targets = new AssignmentTargetValidator(command, root, entities);
        var problems = targets.Problems();
        diagnostics.AddRange(problems);

        var isValid = problems.Count == 0 && !targets.WritesAReferenceWithoutKey();

        return new AssignedValueValidator(command, root, entities, diagnostics).Validate()
            && isValid;
    }
}
