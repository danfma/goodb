using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Holds the names of an entity's members against what C# can take, in the two kinds of type they become: the class of
/// the entity, where a reference is its key, and the records of the shapes that select it.
/// </summary>
internal static class EntityMemberNames
{
    public static IEnumerable<DiagnosticInfo> Problems(EntityModel entity)
    {
        var type = new GeneratedType(entity.Name, $"a member of entity '{entity.Name}'");
        var properties = entity.Properties.Select(Declared).ToList();

        var keys = EntityColumns
            .ToOne(entity)
            .Select(x => Declared(x, EntityColumns.ForeignKeyProperty(x)));

        var references = entity.References.Select(x => Declared(x, Naming.ToPascalCase(x.Name)));

        // A property is in both kinds of type, so what is wrong with it is found twice.
        return GeneratedName
            .Check(type, properties.Concat(keys))
            .Concat(GeneratedName.Check(type, properties.Concat(references)))
            .Distinct();
    }

    private static DeclaredMember Declared(PropertyModel property) =>
        new(
            property.Name,
            Naming.ToPascalCase(property.Name),
            property.NameLocation,
            $"rename it, and keep the name of its column with {{ annotation column(\"{property.NameOverride ?? property.Name}\"); }}"
        );

    private static DeclaredMember Declared(ReferenceModel reference, string csharpName) =>
        new(
            reference.Name,
            csharpName,
            reference.NameLocation,
            reference.Kind == ReferenceKind.Ref
                ? $"rename it, and keep the name of its column with {{ annotation column(\"{reference.NameOverride ?? reference.Name + "_id"}\"); }}"
                : "rename it"
        );
}
