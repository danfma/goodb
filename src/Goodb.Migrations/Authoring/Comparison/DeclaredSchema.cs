using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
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
    public bool HasErrors =>
        Diagnostics.Any(x => x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);

    public static DeclaredSchema Read(
        IReadOnlyList<SchemaSource> sources,
        NamingConvention convention
    )
    {
        var files = sources
            .OrderBy(x => x.Path, System.StringComparer.Ordinal)
            .Select(x => SchemaReader.Read(x.Path, x.Text, convention))
            .ToList();

        var diagnostics = Problems(files, sources, convention).ToList();

        return new DeclaredSchema(
            diagnostics.Any(x => x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error)
                ? []
                : Merged(files),
            diagnostics
        );
    }

    private static IEnumerable<DiagnosticInfo> Problems(
        List<SchemaModel> files,
        IReadOnlyList<SchemaSource> sources,
        NamingConvention convention
    ) =>
        files
            .SelectMany(x => x.Diagnostics)
            // A comment that is not closed is for the parser of units to say.
            .Concat(sources.SelectMany(x => UnitParser.Parse(x.Path, x.Text).Diagnostics))
            .Concat(EntityDeclarations.Repeated(files))
            .Concat(EntityDeclarations.DisagreeingOnSchema(files))
            .Concat(EntityDeclarations.SharingATable(files, convention))
            .Concat(EntityDeclarations.DifferingInCaseAlone(files, convention))
            .Concat(RelationNameRules.Problems(files.Where(x => x.IsValid), convention))
            .Concat(files.Where(x => x.IsValid).SelectMany(x => ColumnProblems(x, convention)))
            .Distinct();

    private static IEnumerable<DiagnosticInfo> ColumnProblems(
        SchemaModel file,
        NamingConvention convention
    ) =>
        file
            .Entities.Where(x => !x.IsAbstract)
            .SelectMany(x =>
                ColumnNameRules
                    .FindColumnCollisions(x, convention)
                    .Concat(ColumnNameRules.FindSystemColumns(x, convention))
            );

    // A reference reaches only what its own file declares, so it reaches the same entity in the module as a whole.
    private static List<SchemaModel> Merged(List<SchemaModel> files) =>
        files
            .GroupBy(x => x.ModuleName, System.StringComparer.Ordinal)
            .Select(x => new SchemaModel(
                x.Key,
                x.First().FilePath,
                new EquatableArray<EntityModel>([
                    .. x.SelectMany(f => f.Entities)
                        .Where(e => !e.IsAbstract)
                        .GroupBy(e => e.Name, System.StringComparer.Ordinal)
                        .Select(e => e.First()),
                ]),
                new EquatableArray<DiagnosticInfo>([]),
                x.Select(f => f.ModuleSchema).FirstOrDefault(s => s is not null)
            ))
            .ToList();
}
