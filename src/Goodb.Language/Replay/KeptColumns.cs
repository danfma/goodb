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
            property.Default,
            property.IsConcurrency,
            Target: null,
            UniqueOverAlone(entity, name, convention),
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

        if (EntityColumns.SingleKey(target.Model) is not { } key)
        {
            migration.Refuse(
                location,
                $"{entity.Name}.{reference.Name} refers to {target.Name}, which has no key of one member."
            );

            return null;
        }

        var convention = migration.Database.Convention;

        return new KeptColumn(
            entity.Module.Name,
            entity.Name,
            reference.Name,
            EntityColumns.ForeignKeyColumn(reference, convention),
            key.DslType,
            Default: null,
            IsConcurrency: false,
            new KeptTarget(target.QualifiedName, target.Name),
            UniqueOverAlone(entity, reference.Name, convention),
            migration.Label
        );
    }

    // The name of the 'unique' over the member alone, which stays with its column.
    private static string? UniqueOverAlone(
        ReplayedEntity entity,
        string member,
        NamingConvention convention
    )
    {
        var found = entity
            .Model.Constrained()
            .FirstOrDefault(x =>
                MemberDeclarations.IsUniqueOverAlone(x.Constraint, x.Owner, member)
            );

        return found.Constraint is null
            ? null
            : entity.Model.NameOf(found.Constraint, found.Owner, convention);
    }
}
