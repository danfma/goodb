using System.IO.Enumeration;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.LanguageServer.Projects;

/// <summary>The names of the files that are read by their name: a change of one of them changes what a project says.</summary>
internal static class WatchedNames
{
    /// <summary>Each a name, or <c>*</c> and an extension.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        "*" + ProjectBuild.SourceExtension,
        "*" + MigrationFileName.Extension,
        "*" + MigrationFileName.FormerExtension,
        MigrationLock.FileName,
        ProjectBuild.ProjectFilePattern,
        ProjectBuild.SharedPropertiesFileName,
        ProjectBuild.SharedTargetsFileName,
    ];

    public static bool Holds(string path)
    {
        var name = Path.GetFileName(path);

        return All.Any(x => FileSystemName.MatchesSimpleExpression(x, name, ignoreCase: false));
    }
}
