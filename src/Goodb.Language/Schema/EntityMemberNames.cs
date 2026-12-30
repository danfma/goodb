using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Records;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Holds the names of an entity's members against what C# can take, in the two kinds of type they become: the class of
/// the entity, where a reference is its key, and the records of the shapes that select it.
/// </summary>
internal static class EntityMemberNames
{
    /// <summary>
    /// What is wrong with the members of the entities, one that they inherit told once, where it is written.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<EntityModel> entities,
        ReferenceTargets targets,
        NamingConvention convention
    ) =>
        InheritedProblems.ToldOnce(
            entities,
            x =>
                Problems(x, targets, convention, $"a member of entity '{x.Name}'", isReason: false),
            x => Problems(x, targets, convention, "a member", isReason: true)
        );

    /// <summary>What is wrong with the members of the C# records that the records become (048).</summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<RecordModel> records,
        NamingConvention convention
    ) =>
        records.SelectMany(x =>
            GeneratedName.Check(
                new GeneratedType(x.Name, $"a member of record '{x.Name}'"),
                x.InOrder().Select(member => Declared(member, convention))
            )
        );

    private static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention,
        string description,
        bool isReason
    )
    {
        var type = new GeneratedType(entity.Name, description);
        var properties = entity.Properties.Select(x => Declared(x, convention)).ToList();

        var references = entity
            .References.Select(x =>
                Declared(
                    x,
                    Naming.ToPascalCase(x.Name),
                    isOneColumn: x.Kind == ReferenceKind.Ref
                        && targets.ColumnsOf(entity, x, convention).Own().Count == 1,
                    convention
                )
            )
            .ToList();

        return GeneratedName
            .Check(type, properties.Concat(references))
            .Concat(
                KeyTypePartProblems(
                    entity,
                    targets,
                    convention,
                    properties,
                    references,
                    description,
                    isReason
                )
            )
            .Distinct();
    }

    // Checks each generated key struct for duplicate C# part names (ORM028) and parts matching the struct name (CS0542; 040, 086).
    private static IEnumerable<DiagnosticInfo> KeyTypePartProblems(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention,
        IReadOnlyList<DeclaredMember> properties,
        IReadOnlyList<DeclaredMember> references,
        string description,
        bool isReason
    )
    {
        var isComposite = EntityColumns.HasCompositeKey(entity);

        foreach (var keyType in ReferenceKeyTypes.AllKeysOf(entity, targets, convention))
        {
            foreach (
                var duplicate in DuplicateKeyParts(
                    entity,
                    keyType,
                    properties,
                    references,
                    isReason
                )
            )
            {
                yield return duplicate;
            }

            if (keyType.IsPrimary && isComposite)
            {
                var key = EntityColumns.KeyMemberNames(entity);

                var refKeys = EntityColumns
                    .ToOne(entity)
                    .SelectMany(x =>
                        targets
                            .ColumnsOf(entity, x, convention)
                            .Own()
                            .Select(part => Declared(x, part.Property, false, convention))
                    );

                var generated = new GeneratedType(keyType.Name, description);

                foreach (
                    var diagnostic in GeneratedName.Check(
                        generated,
                        properties
                            .Concat(refKeys)
                            .Where(x => x.CSharpName == generated.Name && key.Contains(x.Authored))
                    )
                )
                {
                    yield return diagnostic;
                }

                continue;
            }

            foreach (var part in ReferenceKeyTypes.SelfNamedParts(keyType))
            {
                var location =
                    entity
                        .Properties.FirstOrDefault(x => Naming.ToPascalCase(x.Name) == part.Name)
                        ?.NameLocation
                    ?? entity.NameLocation;

                yield return new DiagnosticInfo(
                    DiagnosticDescriptors.KeyTypeNameCollision,
                    location,
                    new EquatableArray<string>([
                        keyType.Name,
                        entity.Name,
                        $"its own member '{part.Name}'",
                    ])
                );
            }
        }
    }

    private static IEnumerable<DiagnosticInfo> DuplicateKeyParts(
        EntityModel entity,
        EntityKeyType keyType,
        IReadOnlyList<DeclaredMember> properties,
        IReadOnlyList<DeclaredMember> references,
        bool isReason
    )
    {
        var seen = new Dictionary<string, string>(System.StringComparer.Ordinal);
        var keyDescription = isReason ? "a key part" : $"a part of key '{keyType.Name}'";

        foreach (var part in keyType.Parts)
        {
            var matched =
                properties.FirstOrDefault(x => x.Authored == part.Member)
                ?? references.FirstOrDefault(x => x.Authored == part.Member);

            var authored = matched?.Authored ?? part.Member ?? part.Name;

            if (seen.TryGetValue(part.Name, out var first))
            {
                yield return new DiagnosticInfo(
                    DiagnosticDescriptors.DuplicateMemberName,
                    matched?.Location ?? entity.NameLocation,
                    new EquatableArray<string>([
                        keyDescription,
                        first,
                        authored,
                        part.Name,
                        matched?.Advice ?? "rename it",
                    ])
                );
            }
            else
            {
                seen.Add(part.Name, authored);
            }
        }
    }

    private static DeclaredMember Declared(RecordMember member, NamingConvention convention) =>
        member.Value is { } value
            ? Declared(value, convention)
            : Declared(
                member.Reference!,
                Naming.ToPascalCase(member.Name),
                isOneColumn: true,
                convention
            );

    private static DeclaredMember Declared(PropertyModel property, NamingConvention convention) =>
        new(
            property.Name,
            Naming.ToPascalCase(property.Name),
            property.NameLocation,
            KeepingColumn(EntityColumns.ValueColumn(property, convention))
        );

    private static DeclaredMember Declared(
        ReferenceModel reference,
        string csharpName,
        bool isOneColumn,
        NamingConvention convention
    ) =>
        new(
            reference.Name,
            csharpName,
            reference.NameLocation,
            reference.Kind == ReferenceKind.Ref && isOneColumn
                ? KeepingColumn(EntityColumns.ForeignKeyColumn(reference, convention))
                : "rename it"
        );

    private static string KeepingColumn(string column) =>
        $"rename it, and keep the name of its column with @column(\"{column}\")";
}
