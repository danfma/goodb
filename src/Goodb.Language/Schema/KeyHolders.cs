using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The key type that a reference holds, as the C# of its owner names it.</summary>
/// <param name="Module">The module of the entity that it is a key of.</param>
/// <param name="Target">That entity.</param>
/// <param name="TargetFile">The file that declares it.</param>
/// <param name="KeyType">The key type.</param>
internal sealed record HeldKey(
    string Module,
    EntityModel Target,
    string TargetFile,
    EntityKeyType KeyType
);

/// <summary>
/// The entities and records that hold a key which is not generated, so that their C# would not compile (#251).
/// </summary>
internal static class KeyHolders
{
    /// <param name="files">The schemas, each entity declared once.</param>
    /// <param name="settings">The settings of the project.</param>
    /// <param name="isMissing">Whether a key type is not generated.</param>
    public static IEnumerable<WithheldType> Of(
        IReadOnlyList<SchemaModel> files,
        ProjectSettings settings,
        Func<HeldKey, bool> isMissing
    ) => files.SelectMany(x => OfFile(x, settings, isMissing));

    /// <summary>
    /// Those that hold the key of an entity which was left out for another of its name (ORM013), or of a name that
    /// differs in case alone (ORM131), where the one that is generated has no such key.
    /// </summary>
    public static IEnumerable<WithheldType> OfRepeatedEntities(
        IReadOnlyList<SchemaModel> files,
        ProjectSettings settings
    )
    {
        var repeated = new HashSet<(string Module, string Name)>(
            files.SelectMany(x => x.Repeated, (file, entity) => (file.ModuleName, entity.Name))
        );

        if (repeated.Count == 0)
        {
            return [];
        }

        var targets = ReferenceTargets.Of([.. files.SelectMany(x => x.Entities)]);

        var generated = files
            .SelectMany(x => x.Entities, (file, entity) => (file.ModuleName, Entity: entity))
            .Where(x => repeated.Contains((x.ModuleName, x.Entity.Name)))
            .ToLookup(
                x => (x.ModuleName, x.Entity.Name),
                x => ReferenceKeyTypes.AllKeysOf(x.Entity, targets, settings.Naming)
            );

        return Of(
            files,
            settings,
            held =>
                repeated.Contains((held.Module, held.Target.Name))
                && !generated[(held.Module, held.Target.Name)]
                    .Any(keys => keys.Any(x => IsSameType(x, held.KeyType)))
        );
    }

    private static IEnumerable<WithheldType> OfFile(
        SchemaModel file,
        ProjectSettings settings,
        Func<HeldKey, bool> isMissing
    )
    {
        // What the emitters read the keys through.
        var targets = ReferenceTargets.Of(file.Reachable);

        bool HoldsAMissingOne(IEnumerable<(ReferenceModel Reference, EntityKeyType? Key)> held) =>
            held.Any(x =>
                x.Key is { } key
                && targets.Target(x.Reference) is { } target
                && isMissing(
                    new HeldKey(
                        x.Reference.TargetModule ?? file.ModuleName,
                        target,
                        // Only an entity that is reached from another file says which one declares it.
                        target.DeclaredIn
                            ?? file.FilePath,
                        key
                    )
                )
            );

        var entities = file
            .Entities.Where(x => !x.IsTemplate)
            .Where(x =>
                HoldsAMissingOne(
                    EntityColumns
                        .ToOne(x)
                        .Select(reference =>
                            (
                                reference,
                                ReferenceKeyTypes
                                    .ForReference(x, reference, targets, settings.Naming)
                                    ?.KeyType
                            )
                        )
                )
            )
            .Select(x => new WithheldType(DeclaredTypeKind.Entity, file.FilePath, x.Name));

        var records = file
            .Records.Where(x =>
                HoldsAMissingOne(
                    x.References.Select(reference =>
                        (reference, KeyOf(reference, targets, settings))
                    )
                )
            )
            .Select(x => new WithheldType(DeclaredTypeKind.Record, file.FilePath, x.Name));

        return entities.Concat(records);
    }

    private static EntityKeyType? KeyOf(
        ReferenceModel reference,
        ReferenceTargets targets,
        ProjectSettings settings
    ) =>
        targets.Target(reference) is { } target
            ? ReferenceKeyTypes.ForKeyParts(
                target,
                reference.KeyParts,
                targets,
                settings.Naming,
                out _
            )
            : null;

    private static bool IsSameType(EntityKeyType first, EntityKeyType second) =>
        first.Name == second.Name
        && first
            .Parts.Select(x => (x.ClrType, x.Name))
            .SequenceEqual(second.Parts.Select(x => (x.ClrType, x.Name)));
}
