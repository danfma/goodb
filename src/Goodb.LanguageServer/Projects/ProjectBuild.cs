using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Projects;

namespace Goodb.LanguageServer.Projects;

/// <summary>
/// What the build of a project does with the files of its folder: which of them it gives to the generator, and what it
/// tells it of the project. <c>Goodb.SourceGeneration.targets</c> says which, with the exclusions of every .NET project.
/// </summary>
/// <param name="Folder">The folder of the project file.</param>
/// <param name="Naming">How the names of the database follow from those of the declarations.</param>
/// <param name="ChecksMigrations">Whether the build judges the migrations and their lock.</param>
/// <param name="RootNamespace">The root namespace of the project.</param>
/// <param name="HasWebAssets">
/// Whether its SDK is one of those of the web, which pass over the folders of front-end packages too.
/// </param>
/// <param name="SharedPropertiesFile">The path of the file with what is shared and read before the project file, when there is one above.</param>
/// <param name="TakesDefaultItems">
/// Whether the build takes the files of the folder by itself. One that does not lists them, which is not read.
/// </param>
internal sealed record ProjectBuild(
    ProjectFolder Folder,
    NamingConvention Naming,
    bool ChecksMigrations,
    string RootNamespace,
    bool HasWebAssets,
    string? SharedPropertiesFile,
    bool TakesDefaultItems
)
{
    /// <summary>What a project file is called.</summary>
    public const string ProjectFilePattern = "*.csproj";

    /// <summary>The file with what the projects below its folder share; the nearest one above counts.</summary>
    public const string SharedPropertiesFileName = "Directory.Build.props";

    /// <summary>The same for what is read after the project file, of which only the references are looked at.</summary>
    public const string SharedTargetsFileName = "Directory.Build.targets";

    /// <summary>The extension of a file with entities and units.</summary>
    public const string SourceExtension = ProjectCheck.Extension;

    private const string MigrationsFolder = "migrations";

    /// <summary>Whether the project references the provider of SQLite and not that of PostgreSQL (059).</summary>
    public bool RunsOnSqliteAlone { get; init; }

    /// <summary>Who sees the generated types (060).</summary>
    public TypeAccessibility Accessibility { get; init; }

    /// <summary>Where the schema has to run (077).</summary>
    public TargetDatabase Database { get; init; }

    /// <summary>The path of the file with what is shared and read after the project file, when there is one above.</summary>
    public string? SharedTargetsFile { get; init; }

    /// <summary>What the rules are told of the project.</summary>
    public ProjectSettings Settings =>
        new(RootNamespace, Folder.Path, Naming, Links: default)
        {
            RunsOnSqliteAlone = RunsOnSqliteAlone,
            Accessibility = Accessibility,
            Database = Database,
        };

    /// <summary>
    /// What the file is to the build; <see langword="null"/> when it is not below the folder, or the build passes over it.
    /// </summary>
    public ProjectFileRole? RoleOf(string path)
    {
        if (FoldersTo(path) is not { } folders || AreExcluded(folders))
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

    /// <summary>Whether the path goes through a folder of the project that the build passes over.</summary>
    public bool PassesOver(string path) => FoldersTo(path) is { } folders && AreExcluded(folders);

    /// <summary>Whether what the file says may change what the project sets.</summary>
    public bool IsSetBy(string path)
    {
        var folder = Path.GetDirectoryName(path);

        if (IsProjectFile(path))
        {
            return folder == Folder.Path;
        }

        return Path.GetFileName(path) is SharedPropertiesFileName or SharedTargetsFileName
            && folder is not null
            && (Folder.Path + Path.DirectorySeparatorChar).StartsWith(
                folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.Ordinal
            );
    }

    /// <summary>Whether the build takes a source file that is put in a folder of the project.</summary>
    public bool TakesFilesOf(string folder) =>
        RoleOf(Path.Combine(folder, "any" + SourceExtension)) is not null;

    /// <summary>
    /// Whether the build passes over a folder: the output of the project, what starts with a dot and, on the web, the
    /// packages of the front end.
    /// </summary>
    /// <param name="name">The name of the folder.</param>
    /// <param name="isTopmost">Whether it is directly in the folder of the project.</param>
    public bool Excludes(string name, bool isTopmost) =>
        name.StartsWith('.')
        || (isTopmost && name is "bin" or "obj")
        || (HasWebAssets && name is "node_modules" or "jspm_packages" or "bower_components");

    public static bool IsProjectFile(string path) =>
        path.EndsWith(ProjectFilePattern[1..], StringComparison.Ordinal);

    // The names of the folders from that of the project to the file; null when it is not below.
    private string[]? FoldersTo(string path)
    {
        var separator = Path.DirectorySeparatorChar;
        var start = Folder.Path.TrimEnd(separator) + separator;

        return path.StartsWith(start, StringComparison.Ordinal)
            ? path[start.Length..].Split(separator)[..^1]
            : null;
    }

    private bool AreExcluded(string[] folders) =>
        folders.Index().Any(x => Excludes(x.Item, isTopmost: x.Index == 0));
}
