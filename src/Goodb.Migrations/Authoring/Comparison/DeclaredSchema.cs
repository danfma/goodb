using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Functions;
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

    /// <summary>The extensions that the files declare (043), each once; none with an error.</summary>
    public IReadOnlyList<DatabaseExtension> Extensions { get; init; } = [];

    /// <summary>The functions of the database that the modules declare (042); none with an error.</summary>
    public IReadOnlyList<(string Module, DatabaseFunction Function)> Functions { get; init; } = [];

    public static DeclaredSchema Read(
        IReadOnlyList<SchemaSource> sources,
        NamingConvention convention,
        TargetDatabase target = TargetDatabase.Every
    )
    {
        var ordered = sources
            .OrderBy(x => x.Path, System.StringComparer.Ordinal)
            .Select(x => (x.Path, x.Text))
            .ToList();

        // Together: an alias of one file serves every file of its module (035).
        var files = SchemaReader.ReadAll(ordered, convention, target);
        var diagnostics = Problems(files, ordered, convention, target).ToList();

        if (diagnostics.Any(x => x.IsError))
        {
            return new DeclaredSchema([], diagnostics);
        }

        return new DeclaredSchema(Merged(files), diagnostics)
        {
            Extensions = ProjectExtensions.Of(files),
            Functions =
            [
                .. ProjectFunctions
                    .InOrder(files)
                    .SelectMany(x => x.Functions.Select(f => (x.ModuleName, f))),
            ],
        };
    }

    private static IEnumerable<DiagnosticInfo> Problems(
        IReadOnlyList<SchemaModel> files,
        IReadOnlyList<(string Path, string Text)> sources,
        NamingConvention convention,
        TargetDatabase target
    ) =>
        files
            .SelectMany(x => SchemaReader.ProblemsOf(x, convention))
            // The build reads the units of each file too, which says what a schema does not: that it names no module.
            .Concat(UnitProblems(sources))
            // The tool does not know the providers of the project, so only its setting says that PostgreSQL runs.
            .Concat(
                EntityDeclarations.ClashesInTheDatabase(
                    files,
                    convention,
                    target,
                    runsOnPostgreSql: target.IsPostgreSqlAlone()
                )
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
            )
            {
                // Every file of a module has all of its session values (041).
                Sessions = x.First().Sessions,
                ModuleFunctions = x.First().ModuleFunctions,
            })
            .ToList();
}
