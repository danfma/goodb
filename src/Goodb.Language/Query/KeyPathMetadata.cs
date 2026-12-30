using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Where a path into the key of an entity ends.</summary>
/// <param name="Owner">The entity that declares <paramref name="Reference"/>, or null at a group key root.</param>
/// <param name="Reference">The reference leading to <paramref name="Entity"/>, or null at a group key root.</param>
/// <param name="Entity">The entity that declares the value, or whose key it is.</param>
/// <param name="Member">The value member, when the path ends at one.</param>
/// <param name="Declarations">Where each member of the path is declared.</param>
internal sealed record KeyPart(
    CatalogEntity? Owner,
    ReferenceModel? Reference,
    CatalogEntity Entity,
    PropertyModel? Member,
    IReadOnlyList<LocationInfo?> Declarations
);

/// <summary>
/// Pure entity key-path metadata helpers shared by <see cref="UnitScope"/> and <see cref="GroupKeyPathResolver"/>
/// (040, 086, 087).
/// </summary>
internal static class KeyPathMetadata
{
    /// <summary>Follows <paramref name="path"/> into the key of <paramref name="entity"/> to the value or entity at its end.</summary>
    public static KeyPart? PartAt(
        EntityCatalog entities,
        CatalogEntity? owner,
        ReferenceModel? currentRef,
        CatalogEntity entity,
        IEnumerable<string> path,
        IReadOnlyList<LocationInfo?> declarations
    )
    {
        if (path.FirstOrDefault() is not { } name)
        {
            return new KeyPart(owner, currentRef, entity, Member: null, declarations);
        }

        if (entity.Model.Properties.FirstOrDefault(x => x.Name == name) is { } property)
        {
            return new KeyPart(
                owner,
                currentRef,
                entity,
                property,
                [.. declarations, property.DeclaredAt]
            );
        }

        return
            entity.Model.References.FirstOrDefault(x => x.Name == name) is { } reference
            && entities.Target(entity, reference) is { } target
            ? PartAt(
                entities,
                entity,
                reference,
                target,
                path.Skip(1),
                [.. declarations, reference.DeclaredAt]
            )
            : null;
    }

    /// <summary>
    /// Resolves the target column name referred to by <paramref name="referred"/> along <paramref name="path"/>
    /// starting at <paramref name="entity"/>.
    /// </summary>
    public static string ReferredColumn(
        EntityCatalog entities,
        NamingConvention convention,
        CatalogEntity entity,
        string referred,
        IEnumerable<string> path
    )
    {
        var currentEntity = entity;
        var currentColumn = referred;

        foreach (var name in path)
        {
            var reference = currentEntity.Model.References.First(x => x.Name == name);

            var part = entities
                .ColumnsOf(currentEntity, reference, convention)
                .FirstOrDefault(x => x.Column == currentColumn);

            // Only a schema that is refused has none, as one with '@primary' on a reference.
            if (part is null)
            {
                return currentColumn;
            }

            currentColumn = part.Referenced;

            currentEntity = entities.Target(currentEntity, reference)!;
        }

        return currentColumn;
    }

    /// <summary>
    /// Resolves the typed entity key for <paramref name="part"/>, preferring the explicit reference key when reached
    /// through a reference and falling back to the entity's primary key (086, 087).
    /// </summary>
    public static EntityKeyType? ResolveKeyType(
        EntityCatalog entities,
        NamingConvention convention,
        KeyPart part
    ) =>
        (
            part.Owner is not null && part.Reference is not null
                ? entities.ReferenceKeyOf(part.Owner, part.Reference, convention)?.KeyType
                : null
        ) ?? entities.KeyTypeOf(part.Entity, default, convention, out _);
}
