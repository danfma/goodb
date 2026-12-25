using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>
/// The schema of a project, read from the text of its <c>.goql</c> files with the parser and the rules of the build
/// (specs/031).
/// </summary>
/// <param name="Modules">One model for each module, which holds the entities that have a table, from every file.</param>
/// <param name="Diagnostics">What is wrong with the schema. With any error, the models are not to be compared.</param>
internal sealed record DeclaredSchema(
    IReadOnlyList<SchemaModel> Modules,
    IReadOnlyList<DiagnosticInfo> Diagnostics
)
{
    public bool HasErrors => Diagnostics.Any(x => x.IsError);

    public static DeclaredSchema Read(
        IReadOnlyList<SchemaSource> sources,
        NamingConvention convention
    )
    {
        List<(string Path, string Text)> ordered =
        [
            .. sources
                .OrderBy(x => x.Path, System.StringComparer.Ordinal)
                .Select(x => (x.Path, x.Text)),
        ];

        // Together: an alias of one file serves every file of its module (035).
        var files = SchemaReader.ReadAll(ordered, convention);
        var diagnostics = Problems(files, ordered, convention).ToList();

        return new DeclaredSchema(
            diagnostics.Any(x => x.IsError) ? [] : Merged(files),
            diagnostics
        );
    }

    private static IEnumerable<DiagnosticInfo> Problems(
        IReadOnlyList<SchemaModel> files,
        IReadOnlyList<(string Path, string Text)> sources,
        NamingConvention convention
    ) =>
        files
            .SelectMany(x => x.Diagnostics)
            // The build reads the units of each file too, which says what a schema does not: that it names no module.
            .Concat(UnitProblems(sources))
            .Concat(EntityDeclarations.Repeated(files))
            .Concat(EntityDeclarations.DisagreeingOnSchema(files))
            .Concat(EntityDeclarations.SharingATable(files, convention))
            .Concat(EntityDeclarations.DifferingInCaseAlone(files, convention))
            .Concat(RelationNameRules.Problems(files.Where(x => x.IsValid), convention))
            .Concat(
                files
                    .Where(x => x.IsValid)
                    .SelectMany(x => ColumnNameRules.Problems(x.Entities, convention))
            )
            .Distinct();

    private static IEnumerable<DiagnosticInfo> UnitProblems(
        IReadOnlyList<(string Path, string Text)> sources
    )
    {
        var names = ProjectNames.Resolve(
            sources.Select(x => FileDeclarations.Read(x.Path, x.Text))
        );

        return sources.SelectMany(
            (x, i) => UnitParser.Parse(x.Path, x.Text, names.Files[i].Module).Diagnostics
        );
    }

    // A reference reaches only what its own file declares, so it reaches the same entity in the module as a whole.
    private static List<SchemaModel> Merged(IReadOnlyList<SchemaModel> files) =>
        files
            .GroupBy(x => x.ModuleName, System.StringComparer.Ordinal)
            .Select(x => new SchemaModel(
                x.Key,
                x.First().FilePath,
                new EquatableArray<EntityModel>([
                    .. x.SelectMany(f => f.Entities)
                        .Where(e => !e.IsTemplate)
                        .GroupBy(e => e.Name, System.StringComparer.Ordinal)
                        .Select(e => e.First()),
                ]),
                new EquatableArray<DiagnosticInfo>([]),
                x.Select(f => f.ModuleSchema).FirstOrDefault(s => s is not null)
            ))
            .ToList();
}
