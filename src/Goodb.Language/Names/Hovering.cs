using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Names;

/// <summary>What there is to show of a name of a checked project.</summary>
internal static class Hovering
{
    /// <param name="project">What the check of the project found.</param>
    /// <param name="names">The index that the check filled.</param>
    /// <param name="name">The name.</param>
    /// <param name="textOf">The text that was checked of a file of the project, by its path.</param>
    /// <param name="convention">The naming convention of the project.</param>
    /// <returns><see langword="null"/> for a name that no file declares.</returns>
    public static Hover? Of(
        CheckedProject project,
        NameIndex names,
        Name name,
        System.Func<string, string?> textOf,
        NamingConvention convention
    )
    {
        if (name.Declaration is not { } declaration || textOf(declaration.FilePath) is not { } text)
        {
            return null;
        }

        var written = textOf(name.Location.FilePath)!
            .Substring(name.Location.TextSpan.Start, name.Location.TextSpan.Length);
        var declared = WrittenDeclaration.Of(declaration, text, convention);
        var fact = names.FactOf(declaration);
        var isUnit = name.Kind is NameKind.Query or NameKind.Mutation;

        return new Hover(
            name.Kind,
            written,
            declared?.Text,
            declared?.Comment,
            isUnit ? null : fact,
            isUnit ? fact : null,
            name.Kind == NameKind.Member ? PlacesOf(project, declaration, convention) : []
        );
    }

    // A member of a trait or of an abstract entity is in the table of each entity that has it.
    private static List<MemberPlace> PlacesOf(
        CheckedProject project,
        LocationInfo declaration,
        NamingConvention convention
    )
    {
        var places = new List<MemberPlace>();

        foreach (var file in project.Files)
        {
            var schema = EntityTables.SchemaOf(file.Schema, convention);

            foreach (var entity in file.Schema.Entities.Where(x => !x.IsTemplate))
            {
                var table = EntityTables.Of(entity, schema, convention);

                foreach (var value in entity.Properties.Where(x => x.NameLocation == declaration))
                {
                    places.Add(
                        new MemberPlace(
                            entity.Name,
                            table.Schema!,
                            table.Name,
                            EntityColumns.ValueColumn(value, convention)
                        )
                    );
                }

                foreach (
                    var reference in entity.References.Where(x => x.NameLocation == declaration)
                )
                {
                    if (reference.Kind == ReferenceKind.Ref)
                    {
                        places.Add(
                            new MemberPlace(
                                entity.Name,
                                table.Schema!,
                                table.Name,
                                EntityColumns.ForeignKeyColumn(reference, convention)
                            )
                        );
                    }
                    else
                    {
                        places.AddRange(
                            PlacesOfElements(project, file, entity, reference, convention)
                        );
                    }
                }
            }
        }

        return places;
    }

    // A collection of entities has no column: its elements point back.
    private static IEnumerable<MemberPlace> PlacesOfElements(
        CheckedProject project,
        CheckedFile file,
        EntityModel owner,
        ReferenceModel collection,
        NamingConvention convention
    )
    {
        var found = project
            .Files.OrderByDescending(x => x.Schema.ModuleName == file.Schema.ModuleName)
            .SelectMany(x => x.Schema.Entities, (x, entity) => (File: x, Entity: entity))
            .FirstOrDefault(x => !x.Entity.IsTemplate && x.Entity.Name == collection.TargetEntity);

        if (found.Entity is not { } element)
        {
            return [];
        }

        var table = EntityTables.Of(
            element,
            EntityTables.SchemaOf(found.File.Schema, convention),
            convention
        );

        return Backlinks
            .Of(element, owner, collection)
            .Select(x => new MemberPlace(
                $"{element.Name}.{x.Name}",
                table.Schema!,
                table.Name,
                EntityColumns.ForeignKeyColumn(x, convention),
                IsOfElements: true
            ));
    }
}
