using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration;

/// <summary>Equatable build configuration projected from analyzer config options (FR-046/FR-053).</summary>
/// <param name="RootNamespace">The consuming project's root namespace, if known.</param>
/// <param name="ProjectDir">The consuming project's directory, if known.</param>
/// <param name="Naming">The project-level database naming convention (default snake_case).</param>
/// <param name="Links">The files that have a <c>Link</c>.</param>
internal readonly record struct GeneratorConfig(
    string? RootNamespace,
    string? ProjectDir,
    NamingConvention Naming,
    EquatableArray<FileLink> Links
)
{
    /// <summary>The namespace of what <paramref name="filePath"/> declares in <paramref name="moduleName"/>.</summary>
    public string NamespaceOf(string filePath, string moduleName)
    {
        var link = Links.FirstOrDefault(x => x.Path == filePath).Link;

        return Emit.Naming.ComputeNamespace(
            RootNamespace,
            ProjectFolders.Of(ProjectDir, filePath, link),
            moduleName
        );
    }
}

/// <summary>The <c>Link</c> that the project gave a file.</summary>
/// <param name="Path">The file path.</param>
/// <param name="Link">Where the file belongs in the project.</param>
internal readonly record struct FileLink(string Path, string Link);
