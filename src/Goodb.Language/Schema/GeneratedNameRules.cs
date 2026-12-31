using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// ORM548: two things that are generated under one name, which C# (CS0101) or the generator (CS8785) would refuse
/// without saying what in the schema made it. The classes of the tables of collections (048) are named after the owner
/// and the member, which no rule of the names of the database sees.
/// </summary>
internal static class GeneratedNameRules
{
    /// <summary>Each clash of the project, told at the later of the two declarations.</summary>
    public static IEnumerable<GeneratedNameClash> Clashes(
        IReadOnlyList<SchemaModel> schemas,
        ProjectSettings settings
    ) =>
        // Of an entity that is declared twice, which is told of itself, one declaration is generated.
        Generated([.. EntityDeclarations.FirstOfEach(schemas)], settings)
            // Two names that differ in case alone are one name of a file.
            .GroupBy(x => (x.Namespace, Name: x.TypeName.ToUpperInvariant()))
            .Where(x => x.Count() > 1)
            .SelectMany(x =>
                Told([
                    .. x.OrderBy(a => a.Location.FilePath, System.StringComparer.Ordinal)
                        .ThenBy(a => a.Location.TextSpan.Start),
                ])
            );

    /// <summary>The entities and records that give their name to the class of a table (#251).</summary>
    public static IEnumerable<WithheldType> Refused(
        IReadOnlyList<SchemaModel> schemas,
        ProjectSettings settings
    ) =>
        from clash in Clashes(schemas, settings)
        let later = clash.Later
        where later.IsSameType && later.Kind is ClashKind.Entity or ClashKind.Record
        select new WithheldType(
            later.Kind == ClashKind.Entity ? DeclaredTypeKind.Entity : DeclaredTypeKind.Record,
            later.SchemaPath,
            later.Declared
        );

    private static IEnumerable<GeneratedNameClash> Told(IReadOnlyList<GeneratedThing> named)
    {
        for (var i = 1; i < named.Count; i++)
        {
            var later = named[i];

            var earlier = named.Take(i).Where(x => AreOne(x, later)).ToList();

            // The same name before one that differs in case: what is the same type is not generated at all.
            if (
                (
                    earlier.FirstOrDefault(x => x.TypeName == later.TypeName)
                    ?? earlier.FirstOrDefault()
                )
                is not { } first
            )
            {
                continue;
            }

            var isExact = first.TypeName == later.TypeName;

            yield return new GeneratedNameClash(
                new DiagnosticInfo(
                    DiagnosticDescriptors.OneGeneratedName,
                    later.Location,
                    new EquatableArray<string>([
                        first.Described,
                        later.Described,
                        isExact ? later.TypeName : $"{first.TypeName}' and '{later.TypeName}",
                    ])
                ),
                new ClashingName(later.Kind, later.Declared, later.SchemaPath, IsSameType: isExact)
            );
        }
    }

    // Only what no other rule tells: one of the two is the class of a table of a collection. Two tables that differ in
    // case are two types in C#, and one name of a generated file, which the generator does not take.
    private static bool AreOne(GeneratedThing first, GeneratedThing later) =>
        (first.Kind == ClashKind.Table || later.Kind == ClashKind.Table)
        && (first.TypeName == later.TypeName || first.Kind == later.Kind);

    private static IEnumerable<GeneratedThing> Generated(
        IReadOnlyList<SchemaModel> schemas,
        ProjectSettings settings
    )
    {
        foreach (var schema in schemas)
        {
            var @namespace = settings.NamespaceOf(schema.FilePath, schema.ModuleName);

            foreach (var item in schema.Records)
            {
                yield return new GeneratedThing(
                    ClashKind.Record,
                    @namespace,
                    item.Name,
                    item.Name,
                    $"the C# record of '{item.Name}'",
                    item.Location,
                    schema.FilePath
                );
            }

            foreach (var entity in schema.Entities.Where(x => !x.IsTemplate).Concat(schema.Views))
            {
                var location = entity.NameLocation ?? EntityDeclarations.FileOf(schema);
                var kind = entity.IsView ? "view" : "entity";

                yield return new GeneratedThing(
                    ClashKind.Entity,
                    @namespace,
                    entity.Name,
                    entity.Name,
                    $"the class of {kind} '{entity.Name}'",
                    location,
                    schema.FilePath
                );

                yield return new GeneratedThing(
                    ClashKind.Binding,
                    @namespace,
                    entity.Name + "Binding",
                    entity.Name,
                    $"the binding of {kind} '{entity.Name}'",
                    location,
                    schema.FilePath
                );

                foreach (var items in CollectionTables.Of(entity))
                {
                    yield return new GeneratedThing(
                        ClashKind.Table,
                        @namespace,
                        CollectionTables.BindingOf(items),
                        items.Name,
                        $"the table of '{items.Name}'",
                        items.NameLocation ?? location,
                        schema.FilePath
                    );
                }
            }
        }
    }

    private sealed record GeneratedThing(
        ClashKind Kind,
        string Namespace,
        string TypeName,
        string Declared,
        string Described,
        LocationInfo Location,
        string SchemaPath
    );
}

/// <summary>What of a schema a file is generated from.</summary>
internal enum ClashKind
{
    Entity,
    Binding,
    Table,
    Record,
}

/// <summary>One clash of generated names.</summary>
/// <param name="Diagnostic">What is told of it.</param>
/// <param name="Later">The later of the two.</param>
internal sealed record GeneratedNameClash(DiagnosticInfo Diagnostic, ClashingName Later);

/// <summary>What of a schema would be generated under a name that is taken.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Declared">The name of the entity, of the record, or of the table of the collection.</param>
/// <param name="SchemaPath">The file that it is generated for.</param>
/// <param name="IsSameType">Whether it is the type itself, or the name of its file alone.</param>
internal sealed record ClashingName(
    ClashKind Kind,
    string Declared,
    string SchemaPath,
    bool IsSameType
);
