using System;
using System.Collections.Generic;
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
    public string NamespaceOf(string filePath, string moduleName) =>
        Emit.Naming.ComputeNamespace(RootNamespace, FoldersOf(filePath), moduleName);

    /// <summary>
    /// The path of a file from the folder of the project, with <c>/</c>. It holds nothing of the machine: a file from
    /// outside of that folder has the folders of its <c>Link</c>, or its name alone.
    /// </summary>
    public string PathInProject(string filePath) =>
        string.Join("/", FoldersOf(filePath).Concat([filePath.Split('/', '\\').Last()]));

    /// <summary>Whether <paramref name="filePath"/> is below the folder of the project.</summary>
    public bool IsInProject(string filePath) =>
        ProjectFolders.Inside(ProjectDir, filePath) is not null;

    /// <summary>
    /// Whether <paramref name="filePath"/>, from outside of the project folder, can be a second path of
    /// <paramref name="projectFile"/>, one of its files: it ends as that one does from the project folder on, and no
    /// <c>Link</c> puts it elsewhere. A project opened through a symbolic link has two such paths for a file that it
    /// lists by its real one.
    /// </summary>
    public bool CanBeSecondPathOf(string filePath, string projectFile)
    {
        var path = PathInProject(projectFile);
        var whole = filePath.Replace('\\', '/');
        var link = LinkOf(filePath)?.Replace('\\', '/');

        // The .NET SDK gives a Link with the name alone to what is listed from outside, which says nothing.
        return whole.EndsWith("/" + path, StringComparison.Ordinal)
            && (link is null || link == path || link == whole.Split('/').Last());
    }

    private IReadOnlyList<string> FoldersOf(string filePath) =>
        ProjectFolders.Of(ProjectDir, filePath, LinkOf(filePath));

    private string? LinkOf(string filePath) => Links.FirstOrDefault(x => x.Path == filePath).Link;
}

/// <summary>The <c>Link</c> that the project gave a file.</summary>
/// <param name="Path">The file path.</param>
/// <param name="Link">Where the file belongs in the project.</param>
internal readonly record struct FileLink(string Path, string Link);
