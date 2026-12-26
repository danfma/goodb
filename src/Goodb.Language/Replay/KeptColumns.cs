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

        return new KeptColumn(
            entity.Module.Name,
            entity.Name,
            name,
            EntityColumns.ValueColumn(property, convention),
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
                migration.Database.References.TargetsOf(entity, model),
                convention
            ),
            migration.Label
        );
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

        if (!EntityColumns.HasIdentity(target.Model))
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
        var columns = targets.ColumnsOf(entity.Model, reference, convention).Own();
        var isComposite = EntityColumns.HasCompositeKey(target.Model);

        var parts = columns
            .Select(x => new KeptPart(
                x.Column,
                isComposite ? x.Referenced : string.Empty,
                x.DslType,
                isComposite ? x.Suffix(convention) : string.Empty
            ))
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
            UniquesOverAlone(entity, reference.Name, targets, convention),
            migration.Label
        )
        {
            Referenced = parts[0].Referenced,
            Suffix = parts[0].Suffix,
            More = new EquatableArray<KeptPart>([.. parts.Skip(1)]),
        };
    }

    // The names of each 'unique' over the member alone, which stay with its column.
    private static EquatableArray<string> UniquesOverAlone(
        ReplayedEntity entity,
        string member,
        ReferenceTargets targets,
        NamingConvention convention
    ) =>
        new([
            .. entity
                .Model.Constrained()
                .Where(x => MemberDeclarations.IsUniqueOverAlone(x.Constraint, x.Owner, member))
                .Select(x => entity.Model.NameOf(x.Constraint, x.Owner, targets, convention))
                .Distinct(System.StringComparer.Ordinal),
        ]);
}
