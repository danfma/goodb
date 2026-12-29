using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Documentation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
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
        if (name.Kind == NameKind.Annotation)
        {
            return AnnotationHover(name, textOf);
        }

        if (name.Declaration is not { } declaration || textOf(declaration.FilePath) is not { } text)
        {
            return null;
        }

        var written = textOf(name.Location.FilePath)!
            .Substring(name.Location.TextSpan.Start, name.Location.TextSpan.Length);

        // The word declares nothing to show: what its mode sends is what there is to say.
        if (name.Kind == NameKind.AtomicBlock)
        {
            return new Hover(
                name.Kind,
                written,
                Declaration: null,
                AtomicModeTelling.Of(names.FactOf(declaration)),
                Type: null,
                Signature: null,
                Places: []
            );
        }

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

        // What the generator makes columns of: of an entity declared twice, the first alone (ORM013).
        var schemas = EntityDeclarations.FirstOfEach(project.Files.Select(x => x.Schema));

        foreach (var model in schemas)
        {
            var schema = EntityTables.SchemaOf(model, convention);

            foreach (var entity in model.Entities.Where(x => !x.IsTemplate))
            {
                var table = EntityTables.Of(entity, schema, convention);

                foreach (var value in entity.Properties.Where(x => x.NameLocation == declaration))
                {
                    places.Add(
                        new MemberPlace(
                            entity.Name,
                            table.Schema!,
                            table.Name,
                            [EntityColumns.ValueColumn(value, convention)]
                        )
                    );
                }

                places.AddRange(
                    entity
                        .Collections.Where(x => x.NameLocation == declaration)
                        .Select(x => PlaceOfTable(model, entity, x, schema, convention))
                );

                foreach (
                    var reference in entity.References.Where(x => x.NameLocation == declaration)
                )
                {
                    if (reference.Kind == ReferenceKind.Ref)
                    {
                        var columns = ReferenceTargets
                            .Of(model.Reachable)
                            .ColumnsOf(entity, reference, convention);

                        places.Add(
                            new MemberPlace(
                                entity.Name,
                                table.Schema!,
                                table.Name,
                                [.. columns.Select(x => x.Column)],
                                DeleteAction: DeleteActionOf(reference, columns)
                            )
                        );
                    }
                    else
                    {
                        places.AddRange(
                            PlacesOfElements(project, model, entity, reference, convention)
                        );
                    }
                }
            }
        }

        return places;
    }

    // A collection with a table of its own has every column of that table.
    private static MemberPlace PlaceOfTable(
        SchemaModel file,
        EntityModel owner,
        TableCollectionModel collection,
        string schema,
        NamingConvention convention
    )
    {
        var element = CollectionTables.Of(owner, collection);
        var table = EntityTables.Of(element, schema, convention);

        return new MemberPlace(
            owner.Name,
            table.Schema!,
            table.Name,
            [
                .. element.References.SelectMany(x => ColumnsOf(file, element, x, convention)),
                .. element.Properties.Select(x => EntityColumns.ValueColumn(x, convention)),
            ]
        );
    }

    // A collection of entities has no column: its elements point back. A name that its module means no entity by, as
    // one that two other modules declare, names none.
    private static IEnumerable<MemberPlace> PlacesOfElements(
        CheckedProject project,
        SchemaModel ofOwner,
        EntityModel owner,
        ReferenceModel collection,
        NamingConvention convention
    )
    {
        var declared = project.Entities.Referred(ofOwner.ModuleName, collection.TargetEntity);

        // A template has no table (and is refused as the element of a collection).
        if (declared?.SeenFrom(string.Empty) is not { Model.IsTemplate: false } element)
        {
            return [];
        }

        var table = EntityTables.Of(element.Model, element.DefaultSchema, convention);

        // The file of the elements says what their references reach, as it does for their table.
        var schema = project
            .Files.Select(x => x.Schema)
            .First(x => x.Entities.Any(y => y.NameLocation == element.Model.NameLocation));

        return Backlinks
            .Of(element.Model, owner, collection)
            .Select(x => new MemberPlace(
                $"{element.Model.Name}.{x.Name}",
                table.Schema!,
                table.Name,
                ColumnsOf(schema, element.Model, x, convention),
                IsOfElements: true
            ));
    }

    private static Hover? AnnotationHover(Name name, System.Func<string, string?> textOf)
    {
        if (textOf(name.Location.FilePath) is not { } text)
        {
            return null;
        }

        var written = text.Substring(name.Location.TextSpan.Start, name.Location.TextSpan.Length);

        if (written != AnnotationCatalog.WhenDeleted)
        {
            return null;
        }

        return new Hover(
            name.Kind,
            written,
            Declaration: "@when_deleted(delete | null)",
            Comment: "Sets the foreign key ON DELETE action: delete emits ON DELETE CASCADE; "
                + "null emits ON DELETE SET NULL (or ON DELETE SET NULL (own_columns) on PostgreSQL 15+ "
                + "when sharing columns of the owner). Database-level actions bypass row-level security "
                + "policies and do not increment @concurrency.",
            Type: null,
            Signature: null,
            Places: []
        );
    }

    private static string? DeleteActionOf(
        ReferenceModel reference,
        IReadOnlyList<ReferenceColumn> columns
    ) =>
        reference.DeleteRule switch
        {
            ForeignKeyDeleteRule.Delete => "ON DELETE CASCADE",
            ForeignKeyDeleteRule.Null when reference.Shared.Count > 0 =>
                $"ON DELETE SET NULL ({string.Join(", ", columns.Own().Select(x => x.Column))})",
            ForeignKeyDeleteRule.Null => "ON DELETE SET NULL",
            _ => null,
        };

    // The columns that the DDL gives a reference, those that it shares with its owner among them.
    private static IReadOnlyList<string> ColumnsOf(
        SchemaModel schema,
        EntityModel owner,
        ReferenceModel reference,
        NamingConvention convention
    ) =>
        [
            .. ReferenceTargets
                .Of(schema.Reachable)
                .ColumnsOf(owner, reference, convention)
                .Select(x => x.Column),
        ];
}
