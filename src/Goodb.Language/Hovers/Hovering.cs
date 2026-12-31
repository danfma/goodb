using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Documentation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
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
            return BuiltInHover(name, textOf, AnnotationTelling.Of);
        }

        if (name.Kind == NameKind.AggregateFunction)
        {
            return BuiltInHover(name, textOf, AggregateTelling.Of);
        }

        if (name is { Kind: NameKind.Function, Declaration: null })
        {
            return BuiltInHover(name, textOf, LanguageFunctionTelling.Of);
        }

        if (name.Kind == NameKind.Rule)
        {
            return RuleHover(name, textOf);
        }

        if (name.Kind == NameKind.Rules)
        {
            return new Hover(
                name.Kind,
                "rules",
                Declaration: "rules { ... }",
                Comment: "Entity-level rules (composite keys, unique constraints, checks, indexes, and policies).",
                Type: null,
                Signature: null,
                Places: []
            );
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

        if (name.Kind == NameKind.JsonCast)
        {
            var type = names.FactOf(declaration);

            return new Hover(
                name.Kind,
                written,
                Declaration: null,
                JsonCastTelling.Of(type),
                Type: type is null ? null : type + "?",
                Signature: null,
                Places: []
            );
        }

        if (name.Kind == NameKind.InZone)
        {
            return new Hover(
                name.Kind,
                written,
                Declaration: null,
                "What the clocks of a time zone show at a DateTime. The zone is a name of IANA, such as "
                    + "\"America/Sao_Paulo\". Missing where the DateTime or the zone is.",
                Type: "LocalDateTime",
                Signature: null,
                Places: []
            );
        }

        if (name.Kind == NameKind.ValueCast)
        {
            return new Hover(
                name.Kind,
                written,
                Declaration: null,
                JsonCastTelling.OfValue(names.FactOf(declaration)),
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
                            [EntityColumns.ValueColumn(value, convention)],
                            ColumnType: value.ColumnType?.Sql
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
                                ForeignKeyClause: ForeignKeyClauseOf(reference, columns)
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

    private static Hover? BuiltInHover(
        Name name,
        System.Func<string, string?> textOf,
        System.Func<string, (string Declaration, string Comment)?> tell
    )
    {
        if (textOf(name.Location.FilePath) is not { } text)
        {
            return null;
        }

        var written = text.Substring(name.Location.TextSpan.Start, name.Location.TextSpan.Length);

        return tell(written) is { } told
            ? new Hover(
                name.Kind,
                written,
                Declaration: told.Declaration,
                Comment: told.Comment,
                Type: null,
                Signature: null,
                Places: []
            )
            : null;
    }

    private static Hover? RuleHover(Name name, System.Func<string, string?> textOf)
    {
        if (textOf(name.Location.FilePath) is not { } text)
        {
            return null;
        }

        var written = text.Substring(name.Location.TextSpan.Start, name.Location.TextSpan.Length);

        return AnnotationTelling.OfRule(written) is { } told
            ? new Hover(
                name.Kind,
                written,
                Declaration: told.Declaration,
                Comment: told.Comment,
                Type: null,
                Signature: null,
                Places: []
            )
            : null;
    }

    // What the foreign key says besides its columns and its target, or null for the defaults of the databases.
    private static string? ForeignKeyClauseOf(
        ReferenceModel reference,
        IReadOnlyList<ReferenceColumn> columns
    )
    {
        var clause = (
            DeleteActionOf(reference, columns)
            + SqlDialectRendererBase.CheckTimeClause(reference.CheckTime)
        ).Trim();

        return clause.Length == 0 ? null : clause;
    }

    private static string? DeleteActionOf(
        ReferenceModel reference,
        IReadOnlyList<ReferenceColumn> columns
    )
    {
        var setNullColumns = ForeignKeys.SetNullColumnsOf(reference.DeleteRule, columns);

        return reference.DeleteRule switch
        {
            ForeignKeyDeleteRule.Delete => "ON DELETE CASCADE",
            ForeignKeyDeleteRule.Null when setNullColumns.Count > 0 =>
                $"ON DELETE SET NULL ({string.Join(", ", setNullColumns)})",
            ForeignKeyDeleteRule.Null => "ON DELETE SET NULL",
            ForeignKeyDeleteRule.Restrict => "ON DELETE RESTRICT",
            _ => null,
        };
    }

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
