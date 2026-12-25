using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Groups;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Projects;

/// <summary>A file of a project.</summary>
internal sealed record ProjectFile(string Path, string Text);

/// <summary>What is known of one file of a project.</summary>
/// <param name="Path">The path it was given by.</param>
/// <param name="Schema">What it declares of the schema.</param>
/// <param name="Units">Its queries and mutations: those that the parser kept.</param>
/// <param name="Diagnostics">The diagnostics that are located in it.</param>
internal sealed record CheckedFile(
    string Path,
    SchemaModel Schema,
    UnitParseResult Units,
    IReadOnlyList<DiagnosticInfo> Diagnostics
);

/// <summary>What is known of a project.</summary>
/// <param name="Files">Each file read, in the order given.</param>
/// <param name="Diagnostics">Every diagnostic of its schema and of its units.</param>
internal sealed record CheckedProject(
    IReadOnlyList<CheckedFile> Files,
    IReadOnlyList<DiagnosticInfo> Diagnostics
);

/// <summary>
/// Says everything that is wrong with the schema and the units of a project, from the files given: the single entry of
/// what is not a build. It holds the files to the rules that the generator holds them to, with two differences, both
/// where the generator writes a file as a whole and so says nothing of units it could say something of: a file with a
/// syntax error still has judged every unit that the parser kept, and a unit that reaches an entity that lacks members
/// (035) silences no unit but itself.
/// </summary>
internal static class ProjectCheck
{
    private const string Extension = ".goql";

    /// <param name="files">
    /// The files of the project; those that are not <c>.goql</c> are left out, and a file given twice by two paths is
    /// read once. Migrations have rules of their own.
    /// </param>
    /// <param name="settings">What the build would say of the project: its naming convention, folder and namespace.</param>
    /// <param name="cancellationToken">Looked at between files and between units.</param>
    /// <exception cref="System.OperationCanceledException">The token was cancelled.</exception>
    public static CheckedProject Run(
        IReadOnlyList<ProjectFile> files,
        ProjectSettings settings,
        CancellationToken cancellationToken = default
    )
    {
        var read = GivenFiles.ReadOnce(
            files.Where(x => x.Path.EndsWith(Extension, System.StringComparison.Ordinal)),
            settings,
            x => x.Path,
            x => x.Text
        );

        // 035: an alias serves every file of its module, so the names are read from all files before any file is.
        var names = ProjectNames.Resolve(
            read.Select(x =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                return FileDeclarations.Read(x.Path, x.Text);
            })
        );

        var schemas = new List<SchemaModel>();
        var units = new List<UnitParseResult>();

        foreach (var file in read)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var module = names.Of(file.Path);

            schemas.Add(
                SchemaReader.ReadBesideUnits(file.Path, file.Text, settings.Naming, module)
            );

            units.Add(UnitParser.Parse(file.Path, file.Text, module.Module));
        }

        var diagnostics = new List<DiagnosticInfo>();
        diagnostics.AddRange(EntityDeclarations.Clashes(schemas, settings));
        diagnostics.AddRange(units.SelectMany(x => x.Diagnostics));

        var declared = EntityDeclarations.FirstOfEach(schemas).ToList();

        foreach (var schema in declared)
        {
            cancellationToken.ThrowIfCancellationRequested();
            diagnostics.AddRange(SchemaReader.ProblemsOf(schema, settings.Naming));
        }

        var paths = read.Select(x => x.Path).ToList();

        diagnostics.AddRange(
            NamespaceUnits
                .Of(
                    paths.Select((x, i) => UnitDeclarations.Of(x, units[i])),
                    declared.Select(DeclaredEntities.Placed),
                    settings
                )
                .SelectMany(x => x.Problems())
        );

        for (var i = 0; i < paths.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            diagnostics.AddRange(
                QueryJudge
                    .Judge(QueryFile.Of(paths[i], units[i]), declared, settings, cancellationToken)
                    .Diagnostics
            );

            diagnostics.AddRange(
                MutationJudge
                    .Judge(
                        CommandFile.Of(paths[i], units[i]),
                        declared,
                        settings,
                        cancellationToken
                    )
                    .Diagnostics
            );
        }

        var located = diagnostics.ToLookup(
            x => x.Location?.FilePath,
            System.StringComparer.Ordinal
        );

        return new CheckedProject(
            [.. paths.Select((x, i) => new CheckedFile(x, schemas[i], units[i], [.. located[x]]))],
            diagnostics
        );
    }
}
