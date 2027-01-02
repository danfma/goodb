using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Groups;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Views;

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
)
{
    /// <summary>What each file declares of the names that serve its whole module.</summary>
    public required IReadOnlyList<FileDeclarations> Declarations { get; init; }

    /// <summary>The entities of the project, as its units are held to them.</summary>
    public required ProjectEntities Entities { get; init; }
}

/// <summary>
/// Says everything that is wrong with the schema and the units of a project, from the files given: the single entry of
/// what is not a build. It holds the files to the rules that the generator holds them to, with two differences, both
/// where the generator writes a file as a whole and so says nothing of units it could say something of: a file with a
/// syntax error still has judged every unit that the parser kept, and a unit that reaches an entity that lacks members
/// (035) silences no unit but itself.
/// </summary>
internal static class ProjectCheck
{
    /// <summary>The extension of a file with entities and units.</summary>
    public const string Extension = ".goql";

    /// <param name="given">
    /// The files of the project; those that are not <c>.goql</c> are left out, and a file given twice by two paths is
    /// read once. Migrations have rules of their own.
    /// </param>
    /// <param name="settings">What the build would say of the project: its naming convention, folder and namespace.</param>
    /// <param name="cancellationToken">Looked at between files and between units.</param>
    /// <exception cref="System.OperationCanceledException">The token was cancelled.</exception>
    public static CheckedProject Run(
        IReadOnlyList<ProjectFile> given,
        ProjectSettings settings,
        CancellationToken cancellationToken = default
    ) => Check(given, settings, names: null, cancellationToken);

    /// <summary>
    /// As the other overload, and tells <paramref name="names"/> what each name of the files names, as far as it was
    /// read and resolved.
    /// </summary>
    public static CheckedProject Run(
        IReadOnlyList<ProjectFile> given,
        ProjectSettings settings,
        NameIndex names,
        CancellationToken cancellationToken = default
    ) => Check(given, settings, names, cancellationToken);

    private static CheckedProject Check(
        IReadOnlyList<ProjectFile> given,
        ProjectSettings settings,
        NameIndex? names,
        CancellationToken cancellationToken
    )
    {
        var (files, declarations) = Read(given, settings, names, cancellationToken);
        var schemas = files.Select(x => x.Schema).ToList();

        var declared = ModuleFunctions.Shared(
            EntityDeclarations.FirstOfEach(schemas),
            settings.Naming,
            settings.Database
        );

        var entities = EntitiesWithViews.Of(
            declared,
            settings,
            names: names,
            cancellationToken: cancellationToken
        );

        List<DiagnosticInfo> diagnostics =
        [
            .. settings.Problems(hasSources: files.Count > 0),
            .. EntityDeclarations.Clashes(schemas, settings),
            .. files.SelectMany(x => x.LineEnds),
            .. files.SelectMany(x => x.Units.Diagnostics),
            .. declared.SelectMany(x =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                return SchemaReader.ProblemsOf(x, settings.Naming, settings.Database);
            }),
            .. CheckCaseWarnings.Problems(declared, settings.Database),
            .. entities.Views.Problems,
            .. RelationNameRules.OfViews(entities.Views.Views, declared, settings),
            .. ProblemsOfNames(files, declared, settings),
            .. FunctionNameRules.Problems(
                schemas,
                files.Select(x => UnitDeclarations.Of(x.Path, x.Units))
            ),
            .. ComputedMemberNameRules.Problems(schemas),
            .. RowMemberNameRules.Problems(schemas, entities),
            .. KeptMemberRules.Problems(schemas, entities),
            .. entities.Functions.Written.Problems,
            .. files.SelectMany(x => ProblemsOfUnits(x, entities, names, cancellationToken)),
        ];

        if (names is not null)
        {
            foreach (var value in entities.Functions.Written.Values)
            {
                names.Describe(value.Location, value.Type);
            }

            foreach (
                var (location, member) in entities.Functions.Written.MembersRead.Concat(
                    ComputedIndexMembers.ReadIn(entities)
                )
            )
            {
                names.ComputedMember(
                    location,
                    member.Function.MemberName,
                    member.Function.Location
                );
            }

            var types = new DeclaredTypes(declarations, entities);

            names.Resolve(
                types.TypeOf,
                types.EntityOf,
                (module, name) => PlaceOf(entities.Functions, module, name, schemas),
                module =>
                    schemas
                        .Where(x => x.ModuleName == module && x.ModuleLocation is not null)
                        .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
                        .Select(x => x.ModuleLocation)
                        .FirstOrDefault()
            );
        }

        var located = diagnostics.ToLookup(
            x => x.Location?.FilePath,
            System.StringComparer.Ordinal
        );

        return new CheckedProject(
            [
                .. files.Select(x => new CheckedFile(
                    x.Path,
                    x.Schema,
                    x.Units,
                    [.. located[x.Path]]
                )),
            ],
            diagnostics
        )
        {
            Declarations = declarations,
            Entities = entities,
        };
    }

    private static FunctionPlace? PlaceOf(
        ProjectFunctions functions,
        string module,
        string name,
        IEnumerable<SchemaModel> schemas
    )
    {
        if (functions.Find(module, name) is { Location: var ofTheDatabase })
        {
            return new FunctionPlace(
                ofTheDatabase,
                ModuleOf(ofTheDatabase, schemas),
                NameKind.DatabaseFunction
            );
        }

        return functions.Written.Find(module, name) is { Function.Location: var written }
            ? new FunctionPlace(written, ModuleOf(written, schemas), NameKind.WrittenFunction)
            : null;
    }

    // Where the file that declares a function names its module.
    private static LocationInfo? ModuleOf(
        LocationInfo function,
        IEnumerable<SchemaModel> schemas
    ) => schemas.First(x => x.FilePath == function.FilePath).ModuleLocation;

    private static (List<ParsedFile> Files, List<FileDeclarations> Declarations) Read(
        IEnumerable<ProjectFile> given,
        ProjectSettings settings,
        NameIndex? index,
        CancellationToken cancellationToken
    )
    {
        var files = GivenFiles.ReadOnce(
            given.Where(x => x.Path.EndsWith(Extension, System.StringComparison.Ordinal)),
            settings,
            x => x.Path,
            x => x.Text
        );

        var declarations = files
            .Select(x =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                index?.Read(x.Path, x.Text);

                return FileDeclarations.Read(x.Path, x.Text);
            })
            .ToList();

        // 035: an alias serves every file of its module, so the names are read from all files before any file is.
        var names = ProjectNames.Resolve(declarations);

        var shared = ProjectDeclarations.Of([
            .. files.Select(
                (x, i) => new DeclaringFile(x.Path, x.Text, declarations[i], names.Of(x.Path))
            ),
        ]);

        List<ParsedFile> parsed =
        [
            .. files.Select(
                (x, i) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var module = shared.NamesOf(names.Of(x.Path));

                    var said = index is not null
                        ? new ParserNames(index, x.Path, declarations[i].ModuleName)
                        : null;

                    return new ParsedFile(
                        x.Path,
                        SchemaReader.ReadBesideUnits(
                            x.Path,
                            x.Text,
                            settings.Naming,
                            settings.Database,
                            module,
                            shared.ImportsOf(declarations[i], module.Module),
                            said
                        ),
                        UnitParser.Parse(x.Path, x.Text, module.Module, said)
                    )
                    {
                        LineEnds = [.. LineEndWarnings.Of(x.Path, x.Text, isMigration: false)],
                    };
                }
            ),
        ];

        // 049: the references are followed over the files once all of them are read.
        var linked = SchemaLinker.Link(
            [.. parsed.Select(x => x.Schema)],
            settings.Naming,
            settings.Database
        );

        return ([.. parsed.Select((x, i) => x with { Schema = linked[i] })], declarations);
    }

    // The names that the units and the entities of a namespace give to types and methods.
    private static IEnumerable<DiagnosticInfo> ProblemsOfNames(
        IEnumerable<ParsedFile> files,
        IEnumerable<SchemaModel> declared,
        ProjectSettings settings
    ) =>
        NamespaceUnits
            .Of(
                files.Select(x => UnitDeclarations.Of(x.Path, x.Units)),
                declared.Select(DeclaredEntities.Placed),
                settings
            )
            .SelectMany(x => x.Problems());

    private static IEnumerable<DiagnosticInfo> ProblemsOfUnits(
        ParsedFile file,
        ProjectEntities entities,
        NameIndex? names,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        return
        [
            .. QueryJudge
                .Judge(QueryFile.Of(file.Path, file.Units), entities, names, cancellationToken)
                .Diagnostics,
            .. MutationJudge
                .Judge(CommandFile.Of(file.Path, file.Units), entities, names, cancellationToken)
                .Diagnostics,
        ];
    }

    private sealed record ParsedFile(string Path, SchemaModel Schema, UnitParseResult Units)
    {
        /// <summary>The warnings of the texts of the file that keep its carriage returns.</summary>
        public required IReadOnlyList<DiagnosticInfo> LineEnds { get; init; }
    }
}
