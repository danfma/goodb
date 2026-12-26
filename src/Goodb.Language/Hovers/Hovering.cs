using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Hovers;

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
        var catalog = new EntityCatalog(project.Entities, string.Empty);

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
                        // A composite key is held in several columns.
                        places.AddRange(
                            ColumnsOfReference(catalog, file, entity, reference, convention)
                                .Select(x => new MemberPlace(
                                    entity.Name,
                                    table.Schema!,
                                    table.Name,
                                    x
                                ))
                        );
                    }
                    else
                    {
                        places.AddRange(
                            PlacesOfElements(project, catalog, file, entity, reference, convention)
                        );
                    }
                }
            }
        }

        return places;
    }

    // A collection of entities has no column: its elements point back. A name that its module means no entity by, as
    // one that two other modules declare, names none.
    private static IEnumerable<MemberPlace> PlacesOfElements(
        CheckedProject project,
        EntityCatalog catalog,
        CheckedFile file,
        EntityModel owner,
        ReferenceModel collection,
        NamingConvention convention
    )
    {
        var declared = project.Entities.Referred(file.Schema.ModuleName, collection.TargetEntity);

        // A template has no table (and is refused as the element of a collection).
        if (declared?.SeenFrom(string.Empty) is not { Model.IsTemplate: false } element)
        {
            return [];
        }

        var table = EntityTables.Of(element.Model, element.DefaultSchema, convention);

        return
            from backlink in Backlinks.Of(element.Model, owner, collection)
            from column in KeyColumns
                .OfReference(backlink, catalog.Target(element, backlink), x => x.Model, catalog.Target, convention)
                .Select(x => x.Column)
            select new MemberPlace(
                $"{element.Model.Name}.{backlink.Name}",
                table.Schema!,
                table.Name,
                column,
                IsOfElements: true
            );
    }

    // The entity is the one of its module, which the member is declared in or copied into.
    private static IEnumerable<string> ColumnsOfReference(
        EntityCatalog catalog,
        CheckedFile file,
        EntityModel entity,
        ReferenceModel reference,
        NamingConvention convention
    ) =>
        catalog.Find(entity.Name, file.Schema.ModuleName) is { } owner
            ? catalog.ColumnsOf(owner, reference, convention).Select(x => x.Column)
            : [EntityColumns.ForeignKeyColumn(reference, convention)];
}
