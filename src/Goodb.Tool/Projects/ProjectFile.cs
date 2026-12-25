using System;
using System.IO;
using System.Linq;
using Goodb.Tool.CommandLine;

namespace Goodb.Tool.Projects;

/// <summary>The C# project whose schema a command reads.</summary>
internal readonly record struct ProjectFile
{
    private const string Extension = ".csproj";

    private ProjectFile(string path) => Path = path;

    /// <summary>The full path of the project file.</summary>
    public string Path { get; }

    public string Directory => System.IO.Path.GetDirectoryName(Path)!;

    public string Name => System.IO.Path.GetFileName(Path);

    public static implicit operator string(ProjectFile self) => self.Path;

    /// <summary>
    /// The project that <paramref name="location"/> names: a project file, or a folder that holds one. Without a
    /// location, the one of the current folder.
    /// </summary>
    public static ProjectFile From(string? location)
    {
        var path = System.IO.Path.GetFullPath(location ?? ".");

        if (File.Exists(path))
        {
            return path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)
                ? new ProjectFile(path)
                : throw new CommandFailedException($"'{path}' is not a C# project file.");
        }

        if (!System.IO.Directory.Exists(path))
        {
            throw new CommandFailedException($"There is no project file or folder '{path}'.");
        }

        var projects = In(path);

        return projects.Length switch
        {
            1 => new ProjectFile(projects[0]),
            0 => throw new CommandFailedException(
                $"There is no project file in '{path}'. Name one with --project."
            ),
            _ => throw new CommandFailedException(
                $"There are several project files in '{path}'. Name one with --project:\n  "
                    + string.Join("\n  ", projects.Select(System.IO.Path.GetFileName))
            ),
        };
    }

    /// <summary>Whether the current folder holds exactly one project.</summary>
    public static bool IsInCurrentFolder() =>
        In(System.IO.Directory.GetCurrentDirectory()).Length == 1;

    private static string[] In(string folder) =>
        [.. System.IO.Directory.GetFiles(folder, "*" + Extension).Order(StringComparer.Ordinal)];
}
