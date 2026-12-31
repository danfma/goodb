using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>The files of the repository with entities and units, by the project that builds them.</summary>
internal static class RepositoryProjects
{
    public static readonly ProjectSettings Settings = new(
        "Sample",
        "/sample",
        NamingConvention.SnakeCase,
        default
    );

    private static readonly string[] Folders = ["samples", "tests", "tooling"];

    public static string Root { get; } = FindRoot();

    public static IReadOnlyList<IReadOnlyList<ProjectFile>> All()
    {
        var files = Folders
            .SelectMany(x =>
                Directory.EnumerateFiles(
                    Path.Combine(Root, x),
                    "*" + ProjectCheck.Extension,
                    SearchOption.AllDirectories
                )
            )
            .Where(x => !IsOutput(x))
            .OrderBy(NameOf, StringComparer.Ordinal);

        return
        [
            .. files
                .GroupBy(ProjectOf)
                .Select(x =>
                    (IReadOnlyList<ProjectFile>)
                        [.. x.Select(path => new ProjectFile(path, File.ReadAllText(path)))]
                ),
        ];
    }

    /// <summary>
    /// The path of a file from the root of the repository, with '/' on every system, as a list of a test writes it.
    /// </summary>
    public static string NameOf(string path) =>
        Path.GetRelativePath(Root, path).Replace(Path.DirectorySeparatorChar, '/');

    // Nor what a project of both databases is refused (108), which the settings of these are.
    private static bool IsOutput(string path) =>
        path.Split(Path.DirectorySeparatorChar)
            .Any(x => x is "bin" or "obj" or "node_modules" or "refused_on_sqlite");

    // The folder of the project file, or for a file that no project builds, itself: an example stands alone.
    private static string ProjectOf(string path)
    {
        for (
            var folder = Path.GetDirectoryName(path)!;
            folder.Length > Root.Length;
            folder = Path.GetDirectoryName(folder)!
        )
        {
            if (Directory.EnumerateFiles(folder, "*.csproj").Any())
            {
                return folder;
            }
        }

        return path;
    }

    private static string FindRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);

        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Goodb.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName
            ?? throw new InvalidOperationException("The repository was not found.");
    }
}
