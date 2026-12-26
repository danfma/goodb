using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What one file takes from its module, and what is wrong with the names it declares.</summary>
internal sealed record FileNames(
    string FilePath,
    ModuleNames Module,
    EquatableArray<DiagnosticInfo> Problems
);

/// <summary>The <see cref="FileNames"/> of every file. Equatable for pipeline caching.</summary>
internal sealed record ProjectNames(EquatableArray<FileNames> Files)
{
    public FileNames Of(string filePath) =>
        Files.FirstOrDefault(x => x.FilePath == filePath)
        ?? new FileNames(filePath, ModuleNames.None, new EquatableArray<DiagnosticInfo>([]));

    /// <summary>The names of every module, from what each file declares, in the order the files are given.</summary>
    public static ProjectNames Resolve(IEnumerable<FileDeclarations> files)
    {
        var given = files.ToList();

        var entities = new EquatableArray<string>([
            .. given
                .SelectMany(x => x.Named)
                .Where(x => x.Kind == DeclaredName.Entity)
                .Select(x => x.Name)
                .Distinct()
                .OrderBy(x => x, System.StringComparer.Ordinal),
        ]);

        var resolved = given
            .Select((File, Index) => (File, Index))
            .OrderBy(x => x.File.FilePath, System.StringComparer.Ordinal)
            .GroupBy(x => x.File.ModuleName)
            .SelectMany(module =>
            {
                var ordered = module.ToList();

                return AliasResolution
                    .Of([.. ordered.Select(x => x.File)])
                    .Zip(ordered, (names, x) => (Names: names, x.Index));
            })
            .OrderBy(x => x.Index)
            .Select(x => x.Names with { Module = x.Names.Module with { Entities = entities } })
            .ToList();

        var (values, problems) = SessionResolution.Of(
            [
                .. given.Select(x => new SessionFile(
                    x.FilePath,
                    x.ModuleName,
                    [.. x.Sessions],
                    [.. x.Scalars.Select(s => (s.Name, s.Base))]
                )),
            ],
            x => resolved[x].Module
        );

        return new ProjectNames(
            new EquatableArray<FileNames>([
                .. resolved.Select(
                    (x, i) =>
                        x with
                        {
                            Module = x.Module with
                            {
                                Sessions = new EquatableArray<SessionValueModel>([
                                    .. values[given[i].ModuleName],
                                ]),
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
