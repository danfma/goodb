using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.LanguageServer.Projects;

/// <summary>
/// What the build of a project does with the files of its folder: which of them it gives to the generator, and what it
/// tells it of the project. <c>Goodb.SourceGeneration.targets</c> says which, with the exclusions of every .NET project.
/// </summary>
/// <param name="Folder">The folder of the project file.</param>
/// <param name="Naming">How the names of the database follow from those of the declarations.</param>
/// <param name="ChecksMigrations">Whether the build judges the migrations and their lock.</param>
internal sealed record ProjectBuild(
    ProjectFolder Folder,
    NamingConvention Naming,
    bool ChecksMigrations
)
{
    /// <summary>What a project file is called.</summary>
    public const string ProjectFilePattern = "*.csproj";

    /// <summary>The file with what the projects below its folder share; the nearest one above counts.</summary>
    public const string SharedFileName = "Directory.Build.props";

    /// <summary>The extension of a file with entities and units.</summary>
    public const string SourceExtension = ".goql";

    private const string MigrationsFolder = "migrations";

    /// <summary>What the rules are told of the project.</summary>
    public ProjectSettings Settings =>
        new(RootNamespace: null, Folder.Path, Naming, Links: default);

    /// <summary>
    /// What the file is to the build; <see langword="null"/> when it is not below the folder, or the build passes over it.
    /// </summary>
    public ProjectFileRole? RoleOf(string path)
    {
        var separator = Path.DirectorySeparatorChar;
        var start = Folder.Path.TrimEnd(separator) + separator;

        if (!path.StartsWith(start, StringComparison.Ordinal))
        {
            return null;
        }

        var folders = path[start.Length..].Split(separator)[..^1];

        if (folders.Index().Any(x => Excludes(x.Item, isTopmost: x.Index == 0)))
        {
            return null;
        }

        if (path.EndsWith(SourceExtension, StringComparison.Ordinal))
        {
            return ProjectFileRole.Source;
        }

        return folders is [MigrationsFolder] && MigrationDirectoryFile.IsOne(path)
            ? ProjectFileRole.Migration
            : null;
    }

    /// <summary>Whether the build passes over a folder: the output of the project, and what starts with a dot.</summary>
    /// <param name="name">The name of the folder.</param>
    /// <param name="isTopmost">Whether it is directly in the folder of the project.</param>
    public static bool Excludes(string name, bool isTopmost) =>
        name.StartsWith('.') || (isTopmost && name is "bin" or "obj");
}
