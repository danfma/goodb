using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>What a member leaves behind when it is kept.</summary>
internal static class KeptColumns
{
    /// <summary>The column that a member of an entity leaves when it is kept; null once it is refused.</summary>
    public static KeptColumn? Of(
        ReplayedMigration migration,
        ReplayedEntity entity,
        string name,
        LocationInfo location
    )
    {
        var model = entity.Model;

        if (model.References.FirstOrDefault(x => x.Name == name) is { } reference)
        {
            return OfReference(migration, entity, reference, location);
        }

        var property = model.Properties.First(x => x.Name == name);
        var convention = migration.Database.Convention;

        var column = EntityColumns.ValueColumn(property, convention);

        return new KeptColumn(
            entity.Module.Name,
            entity.Name,
            name,
            column,
            property.DslType,
            // A default of the session is not kept: nothing sets the value for a column that no program names.
            property.Default?.Session
                is null
                ? property.Default
                : null,
            property.IsConcurrency,
            Target: null,
            UniquesOverAlone(
                entity,
                name,
                [column],
                migration.Database.References.TargetsOf(entity, model),
                convention
            ),
            migration.Label
        )
        {
            ColumnType = property.ColumnType,
            Size = property.Size,
        };
    }

    /// <summary>
    /// Whether a member that the reference shares is gone, or cannot hold its part, which it says. What is kept then
    /// would have the columns of a reference that shares nothing, which the table never had, and the rules at the end of
    /// a migration do not read what is kept.
    /// </summary>
    /// <param name="migration">The migration.</param>
    /// <param name="entity">The entity of the reference.</param>
    /// <param name="reference">The reference.</param>
    /// <param name="location">The <c>keep</c>, where it is said when this migration did not take the member away.</param>
    /// <param name="remedy">What to write before the member leaves.</param>
    public static bool RefuseUnheldShare(
        ReplayedMigration migration,
        ReplayedEntity entity,
        ReferenceModel reference,
        LocationInfo location,
        string remedy
    )
    {
        var problem = migration
            .Database.References.TargetsOf(entity, entity.Model)
            .SharedProblemOf(entity.Model, reference, migration.Database.Convention);

        if (problem is not { Kind: SharedProblemKind.UnfitMember, HoldsColumns: false })
        {
            return false;
        }

        var (part, member, why) = (problem.Said[0], problem.Said[1], problem.Said[2]);

        migration.Report(
            new DiagnosticInfo(
                DiagnosticDescriptors.UnfitSharedMember,
                migration.LeftMembers.TryGetValue((entity, member), out var left) ? left : location,
                new EquatableArray<string>([
                    reference.Name,
                    reference.TypeName,
                    part,
                    member,
                    $"{why}; write '{remedy}' before this",
                ])
            )
        );

        return true;
    }

    /// <summary>
    /// The column that a reference leaves when it is kept, of the type that the key of its target has now; null once it
    /// is refused.
    /// </summary>
    public static KeptColumn? OfReference(
        ReplayedMigration migration,
        ReplayedEntity entity,
        ReferenceModel reference,
        LocationInfo location
    )
    {
        if (migration.Reached(entity, reference, out var problem) is not { } target)
        {
            migration.Refuse(location, problem);

            return null;
        }

        if (!reference.HasExplicitKey && !EntityColumns.HasIdentity(target.Model))
        {
            migration.Refuse(
                location,
                $"{entity.Name}.{reference.Name} refers to {target.Name}, which has no key that it can hold."
            );

            return null;
        }

        var convention = migration.Database.Convention;
        var targets = migration.Database.References.TargetsOf(entity, entity.Model);
        // A column that the reference shares stays with the member that holds it.
        var parts = PartsOf(entity.Model, reference, targets, convention);

        if (parts.Count == 0)
        {
            migration.Refuse(location, NoOwnColumnsToKeepMessage(entity.Name, reference.Name));

            return null;
        }

        var held = targets.ColumnsOf(entity.Model, reference, convention);
        var own = held.Own();
        var size = own.Count == 1 ? own[0].Size : null;

        var paths = own.Select(x => KeyParts.PathOf(target, x.Path, migration.Database.References))
            .ToList();

        return new KeptColumn(
            entity.Module.Name,
            entity.Name,
            reference.Name,
            parts[0].Column,
            parts[0].Type,
            Default: null,
            IsConcurrency: false,
            new KeptTarget(target.QualifiedName, target.Name),
            UniquesOverAlone(
                entity,
                reference.Name,
                [.. parts.Select(x => x.Column)],
                targets,
                convention
            ),
            migration.Label
        )
        {
            ColumnType = parts[0].ColumnType,
            Size = size,
            Referenced = parts[0].Referenced,
            Suffix = parts[0].Suffix,
            Path = paths[0],
            More = new EquatableArray<KeptPart>([
                .. parts.Zip(paths, (part, path) => part with { Path = path }).Skip(1),
            ]),
            Held = held,
        };
    }

    /// <summary>The columns that a reference has of its own, each with the part of a key of several that it holds.</summary>
    public static List<KeptPart> PartsOf(
        EntityModel owner,
        ReferenceModel reference,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var all = targets.ColumnsOf(owner, reference, convention);
        var own = all.Own();
        var isComposite = ReferredKey.IsNamedByParts(reference, targets.Target(reference), all);

        return
        [
            .. own.Select(x => new KeptPart(
                x.Column,
                isComposite ? x.Referenced : string.Empty,
                x.DslType,
                isComposite ? x.Suffix(convention) : string.Empty
            )
            {
                ColumnType = x.ColumnType,
            }),
        ];
    }

    /// <summary>
    /// Whether a kept reference would come back outside 'declare' while a part is not in its key as it was, which it says.
    /// </summary>
    /// <param name="migration">The migration.</param>
    /// <param name="kept">The reference.</param>
    /// <param name="location">The <c>restore</c>.</param>
    /// <param name="otherwise">What to do when the parts do not take their names again.</param>
    public static bool RefuseOtherParts(
        ReplayedMigration migration,
        KeptColumn kept,
        LocationInfo location,
        string otherwise
    )
    {
        if (migration.IsDeclared || !kept.HasOtherParts)
        {
            return false;
        }

        var columns = string.Join(", ", kept.Parts.Select(x => $"'{x.Column}'"));

        migration.Refuse(
            location,
            $"{kept.Entity}.{kept.Member} was kept with the columns {columns}, and parts of the key of "
                + $"{kept.Target!.Name} "
                + (
                    kept.Parts.Any(x => x.HasLeftTheKey)
                        ? "are gone since, though others may have their names; "
                        : "were renamed since; a part that was renamed has to take its name again for the restore; "
                            + "otherwise "
                )
                + $"{otherwise}."
        );

        return true;
    }

    /// <summary>The targets of the references of a kept entity, which have the columns that they had when it was kept.</summary>
    /// <param name="entities">The entities that the other references reach.</param>
    /// <param name="references">The references as they were kept.</param>
    /// <param name="shared">Those that share every part.</param>
    public static ReferenceTargets TargetsOf(
        IReadOnlyList<EntityModel> entities,
        IEnumerable<KeptColumn> references,
        IReadOnlyDictionary<string, SharedReferenceKept> shared
    ) =>
        ReferenceTargets.OfKept(
            entities,
            references
                .Select(x => new KeyValuePair<string, IReadOnlyList<ReferenceColumn>>(
                    x.Member,
                    x.Held
                ))
                .Concat(
                    shared.Select(x => new KeyValuePair<string, IReadOnlyList<ReferenceColumn>>(
                        x.Key,
                        x.Value.Columns
                    ))
                )
                .ToDictionary(x => x.Key, x => x.Value)
        );

    /// <summary>The refusal message when <c>keep</c> targets an all-shared reference with no own columns (086).</summary>
    public static string NoOwnColumnsToKeepMessage(string entity, string member) =>
        $"{entity}.{member} shares every part of its key and has no column of its own to keep; "
        + $"write 'drop {member}' to remove the foreign key.";

    // The names of each 'unique' over the member alone, which stay with its column. One over some of the columns of the
    // reference, or over a column that it shares, does not: a kept member has nothing but its own columns (040).
    private static EquatableArray<string> UniquesOverAlone(
        ReplayedEntity entity,
        string member,
        IReadOnlyList<string> own,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var model = entity.Model;

        bool IsOverItsColumns(ConstraintModel constraint, PropertyModel? owner) =>
            owner is not null
            || model
                .ConstraintColumns(constraint.Targets, targets, convention)
                .SequenceEqual(own, System.StringComparer.Ordinal);

        return new([
            .. model
                .Constrained()
                .Where(x =>
                    MemberDeclarations.IsUniqueOverAlone(x.Constraint, x.Owner, member)
                    && IsOverItsColumns(x.Constraint, x.Owner)
                )
                .Select(x => model.NameOf(x.Constraint, x.Owner, targets, convention))
                .Distinct(System.StringComparer.Ordinal),
        ]);
    }
}
