using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What one file takes from its module, and what is wrong with the names it declares.</summary>
internal sealed record FileNames(
    string FilePath,
    ModuleNames Module,
    EquatableArray<DiagnosticInfo> Problems
)
{
    /// <summary>The module that the file declares.</summary>
    public string ModuleName { get; init; } = ModuleNames.UnnamedModule;
}

/// <summary>The <see cref="FileNames"/> of every file. Equatable for pipeline caching.</summary>
internal sealed record ProjectNames(EquatableArray<FileNames> Files)
{
    public FileNames Of(string filePath) =>
        Files.FirstOrDefault(x => x.FilePath == filePath)
        ?? new FileNames(filePath, ModuleNames.None, new EquatableArray<DiagnosticInfo>([]));

    /// <summary>The names of one file with the records of every file of its module (055).</summary>
    public static FileNames WithRecords(FileNames file, IReadOnlyList<RecordModel> records) =>
        file with
        {
            Module = file.Module with
            {
                RecordModels = new EquatableArray<RecordModel>([
                    .. records.Where(x => x.Module == file.ModuleName),
                ]),
            },
        };

    /// <summary>The names of every module, from what each file declares, in the order the files are given.</summary>
    public static ProjectNames Resolve(IEnumerable<FileDeclarations> files)
    {
        var given = files.ToList();

        var entities = given
            .SelectMany(
                x => x.Named.Where(n => n.Kind == DeclaredName.Entity),
                (file, named) => (file.ModuleName, named.Name)
            )
            .SelectMany(x => new[] { x.Name, QualifiedTypeName.Join(x.ModuleName, x.Name) })
            .Distinct()
            .OrderBy(x => x, System.StringComparer.Ordinal);

        var declaredEntities = new EquatableArray<string>([.. entities]);
        var across = NamesAcrossModules.Of(given);

        var resolved = given
            .Select((File, Index) => (File, Index))
            .OrderBy(x => x.File.FilePath, System.StringComparer.Ordinal)
            .GroupBy(x => x.File.ModuleName)
            .SelectMany(module =>
            {
                var ordered = module.ToList();

                return AliasResolution
                    .Of([.. ordered.Select(x => x.File)], across.SeenFrom(module.Key))
                    .Zip(ordered, (names, x) => (Names: across.AddedTo(names, x.File), x.Index));
            })
            .OrderBy(x => x.Index)
            .Select(x =>
                x.Names with
                {
                    Module = x.Names.Module with { Entities = declaredEntities },
                }
            )
            .ToList();

        var modules = resolved
            .Select((x, i) => (given[i].ModuleName, x.Module))
            .GroupBy(x => x.ModuleName)
            .ToDictionary(x => x.Key, x => x.First().Module);

        resolved = [.. resolved.Select((x, i) => across.ScalarsAddedTo(x, given[i], modules))];

        var (values, problems) = SessionResolution.Of(
            [
                .. given.Select(x => new SessionFile(
                    x.FilePath,
                    x.ModuleName,
                    [.. x.Sessions],
                    [.. x.Scalars]
                )),
            ],
            x => resolved[x].Module
        );

        var seen = given
            .Select(x => x.ModuleName)
            .Distinct()
            .ToDictionary(
                x => x,
                x => new EquatableArray<SessionValueModel>([
                    .. SeenSessions.From(x, values.Select(y => (y.Key, y.AsEnumerable()))),
                ]),
                System.StringComparer.Ordinal
            );

        return new ProjectNames(
            new EquatableArray<FileNames>([
                .. resolved.Select(
                    (x, i) =>
                        x with
                        {
                            ModuleName = given[i].ModuleName,
                            Module = x.Module with
                            {
                                Sessions = new EquatableArray<SessionValueModel>([
                                    .. values[given[i].ModuleName],
                                ]),
                                SeenSessions = seen[given[i].ModuleName],
                            },
                            Problems = new EquatableArray<DiagnosticInfo>([
                                .. x.Problems,
                                .. problems[i],
                            ]),
                        }
                ),
            ])
        );
    }

    /// <summary>What has each name of a type, by module.</summary>
    public static IReadOnlyDictionary<
        string,
        IReadOnlyDictionary<string, NameHolder>
    > HoldersByModule(IEnumerable<FileDeclarations> files) =>
        files
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .GroupBy(x => x.ModuleName)
            .ToDictionary(x => x.Key, x => AliasResolution.HoldersOf([.. x]));
}
