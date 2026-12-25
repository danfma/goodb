using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What one file takes from its module, and what is wrong with the names it declares.</summary>
internal sealed record FileTypes(
    string FilePath,
    ModuleAliases Module,
    EquatableArray<DiagnosticInfo> Problems
);

/// <summary>The <see cref="FileTypes"/> of every file. Equatable for pipeline caching.</summary>
internal sealed record ModuleTypes(EquatableArray<FileTypes> Files)
{
    public FileTypes Of(string filePath) =>
        Files.FirstOrDefault(x => x.FilePath == filePath)
        ?? new FileTypes(filePath, ModuleAliases.None, new EquatableArray<DiagnosticInfo>([]));

    /// <summary>The names of every module, from what each file declares.</summary>
    public static ModuleTypes Resolve(IEnumerable<FileDeclarations> files)
    {
        var resolved = files
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .GroupBy(x => x.ModuleName)
            .SelectMany(x => AliasResolution.Of([.. x]));

        return new ModuleTypes(new EquatableArray<FileTypes>([.. resolved]));
    }
}
