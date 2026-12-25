using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
    /// <param name="schemas">The schemas of every file, each entity declared once.</param>
    /// <param name="settings">The settings of the project.</param>
    /// <param name="cancellationToken">Looked at before each unit.</param>
    public static JudgedMutations Judge(
        CommandFile file,
        IEnumerable<SchemaModel> schemas,
        ProjectSettings settings,
        CancellationToken cancellationToken = default
    )
    {
        var entities = new EntityCatalog(
            schemas,
            settings,
            settings.NamespaceOf(file.FilePath, file.ModuleName)
        );

        var diagnostics = new List<DiagnosticInfo>();
        var mutations = new List<PlannedMutation>();
        var reachesLackingEntity = false;

        foreach (var command in file.Commands)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var reachedBefore = entities.LackingEntitiesReached;
            var found = new List<DiagnosticInfo>();
            var plan = Judge(command, file.ModuleName, entities, settings.Naming, found);

            // The alias is reported where it is declared, and nothing that follows from it is (035).
            if (entities.LackingEntitiesReached > reachedBefore)
            {
                reachesLackingEntity = true;
                continue;
            }

            diagnostics.AddRange(found.Where(x => !command.Unfinished.Explains(x)));

            // A plan of what is left would be of another statement than the one written.
            if (plan is not null && !command.WritesLessThanWritten)
            {
                mutations.Add(plan);
            }
        }

        return new JudgedMutations(mutations, diagnostics, reachesLackingEntity);
    }

    // The plan of the mutation, or null after reporting why there is none.
    private static PlannedMutation? Judge(
        CommandModel command,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics
    )
    {
        // Its name is reported with the names of the other units; there is no method to write for it.
        if (!GeneratedName.IsIdentifier(Naming.ToPascalCase(command.Name)))
        {
            return null;
        }

        if (entities.Find(command.RootEntity, module) is not { } root)
        {
            diagnostics.Add(
                entities.Unresolved(command.Name, command.RootEntity, command.RootLocation!)
            );

            return null;
        }

        if (!Validate(command, root, entities, diagnostics))
        {
            return null;
        }

        if (new ReturningValidator(command, root).Untellable() is { } untellable)
        {
            diagnostics.Add(untellable);

            return null;
        }

        return ValidateBindings(command, root, module, entities, diagnostics)
            ? MutationPlanner.Plan(command, module, entities, convention, diagnostics)
            : null;
    }

    // Each `with` binding's command against its (possibly different) entity, then what each binding holds against what
    // it is assigned to (FR-021/FR-022).
    private static bool ValidateBindings(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        List<DiagnosticInfo> diagnostics
    )
    {
        var bindingsOk = true;

        foreach (var binding in command.Bindings)
        {
            if (entities.Find(binding.Command.RootEntity, module) is not { } boundRoot)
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

            if (!Validate(bound, boundRoot, entities, diagnostics))
            {
                bindingsOk = false;
            }
        }

        var bindingValues = new WithBindingValidator(command.Name, module, entities, diagnostics);

        return bindingsOk && bindingValues.Validate(command, root);
    }

    private static bool Validate(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        List<DiagnosticInfo> diagnostics
    )
    {
        var ok = ValidateValues(command, root, entities, diagnostics);
        ok &= ValidateConflict(command, root, entities, diagnostics);

        var overruled = new FilledMemberValidator(command, root).Problems();
        diagnostics.AddRange(overruled);
        ok &= overruled.Count == 0;

        var incomplete = AssignmentListValidator.Problems(
            command,
            root.Model,
            entities.PositionsOf(root)
        );

        diagnostics.AddRange(incomplete);
        ok &= incomplete.Count == 0;

        var unreturnable = new ReturningValidator(command, root).Problems();
        diagnostics.AddRange(unreturnable);

        return unreturnable.Count == 0 && ok;
    }

    // What 'on conflict' says, and the values of its 'update' block, which are assigned as those of an 'update' are.
    private static bool ValidateConflict(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (command.Conflict is not { } conflict)
        {
            return true;
        }

        var problems = new ConflictClauseValidator(
            command,
            conflict,
            root,
            entities.PositionsOf(root)
        ).Problems();

        diagnostics.AddRange(problems);

        var update = command with { Assignments = conflict.Assignments };

        // The values are checked only once the clause is accepted: its problems are reported first.
        return problems.Count == 0 && ValidateValues(update, root, entities, diagnostics);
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
