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
            x => Problems(x, targets, convention, $"a member of entity '{x.Name}'"),
            x => Problems(x, targets, convention, "a member")
        );

    private static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention,
        string description
    )
    {
        var type = new GeneratedType(entity.Name, description);
        var properties = entity.Properties.Select(x => Declared(x, convention)).ToList();

        var keys = EntityColumns
            .ToOne(entity)
            .SelectMany(x =>
            {
                var columns = targets.ColumnsOf(entity, x, convention).Own();

                return columns.Select(part =>
                    Declared(x, part.Property, columns.Count == 1, convention)
                );
            });

        var references = entity.References.Select(x =>
            Declared(x, Naming.ToPascalCase(x.Name), isOneColumn: true, convention)
        );

        // A property is in both kinds of type, so what is wrong with it is found twice.
        return GeneratedName
            .Check(type, properties.Concat(keys))
            .Concat(GeneratedName.Check(type, properties.Concat(references)))
            .Distinct();
    }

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
