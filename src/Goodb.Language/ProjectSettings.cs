using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration;

/// <summary>
/// What a project says of itself to whatever reads its files: in a build, the analyzer config options (FR-046/FR-053).
/// Equatable, so that the generator stays incremental.
/// </summary>
/// <param name="RootNamespace">The consuming project's root namespace, if known.</param>
/// <param name="ProjectDir">The consuming project's directory, if known.</param>
/// <param name="Naming">The project-level database naming convention (default snake_case).</param>
/// <param name="Links">The files that have a <c>Link</c>.</param>
internal readonly record struct ProjectSettings(
    string? RootNamespace,
    string? ProjectDir,
    NamingConvention Naming,
    EquatableArray<FileLink> Links
)
{
    /// <summary>
    /// Whether the project references the provider of SQLite and not that of PostgreSQL, so that its units can run on
    /// SQLite alone (059). A project that references neither may be run on either.
    /// </summary>
    public bool RunsOnSqliteAlone { get; init; }

    /// <summary>Whether PostgreSQL may create the tables: the project says so, or its providers do not deny it.</summary>
    public bool RunsOnPostgreSql => Database.IsPostgreSqlAlone() || !RunsOnSqliteAlone;

    /// <summary>Who sees the generated types (060).</summary>
    public TypeAccessibility Accessibility { get; init; }

    /// <summary>Where the schema has to run (077).</summary>
    public TargetDatabase Database { get; init; }

    /// <summary>What is wrong with the settings themselves, which no file of the project is the place of.</summary>
    public IEnumerable<DiagnosticInfo> Problems()
    {
        if (Accessibility == TypeAccessibility.Unrecognized)
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.UnrecognizedAccessibility,
                null,
                default
            );
        }

        if (Database == TargetDatabase.Unrecognized)
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.UnrecognizedDatabase,
                null,
                default
            );
        }
    }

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

    /// <summary>The <c>Link</c> that the project gave <paramref name="filePath"/>, if any.</summary>
    public string? LinkOf(string filePath) => Links.FirstOrDefault(x => x.Path == filePath).Link;

    private IReadOnlyList<string> FoldersOf(string filePath) =>
        ProjectFolders.Of(ProjectDir, filePath, LinkOf(filePath));
}

/// <summary>The <c>Link</c> that the project gave a file.</summary>
/// <param name="Path">The file path.</param>
/// <param name="Link">Where the file belongs in the project.</param>
internal readonly record struct FileLink(string Path, string Link);
