using Goodb.LanguageServer.Projects;
using Goodb.SourceGeneration.Emit;

namespace Goodb.LanguageServer.Tests.Projects;

/// <summary>Projects that are saved nowhere: what a disk would hold, by path.</summary>
internal sealed class SavedFolders : IProjectStore
{
    public Dictionary<string, string> Files { get; } = [];

    /// <summary>The folders with a project file.</summary>
    public HashSet<string> Projects { get; } = [];

    /// <summary>
    /// Whether a name is found however its accents are written, as on the disk of macOS. What is listed keeps the way
    /// it was saved.
    /// </summary>
    public bool IgnoresNormalization { get; set; }

    /// <summary>Whether a name is found in either case, as on the disk of macOS.</summary>
    public bool IgnoresCase { get; set; }

    /// <summary>The files that are there and cannot be read now.</summary>
    public HashSet<string> Unreadable { get; } = [];

    /// <summary>Called before the files of a project are listed.</summary>
    public Action<string> OnList { get; set; } = _ => { };

    public List<string> Listed { get; } = [];

    /// <summary>The files that were read, in order.</summary>
    public List<string> FilesRead { get; } = [];

    public ProjectFolder? NearestProject(string folder)
    {
        for (var next = folder; !string.IsNullOrEmpty(next); next = Path.GetDirectoryName(next))
        {
            if (Projects.Contains(next))
            {
                return ProjectFolder.From(next);
            }
        }

        return null;
    }

    public ProjectBuild BuildOf(ProjectFolder folder) =>
        new(
            folder,
            NamingConvention.SnakeCase,
            ChecksMigrations: true,
            RootNamespace: "Shop",
            HasWebAssets: false,
            SharedPropertiesFile: null,
            TakesDefaultItems: true
        );

    public bool IsFolder(string path) =>
        Files.Keys.Any(x => x.StartsWith(path + "/", StringComparison.Ordinal));

    public FileListing FilesOf(ProjectBuild project)
    {
        OnList(project.Folder);
        Listed.Add(project.Folder);

        return new FileListing(
            [.. Files.Keys.Where(x => project.RoleOf(x) is not null).Order(StringComparer.Ordinal)],
            Unlisted: []
        );
    }

    public bool Lists(string path) => Files.ContainsKey(path);

    public SavedFile Read(string path)
    {
        FilesRead.Add(path);

        var saved = SavedPathOf(path);

        return Unreadable.Contains(saved) ? SavedFile.Unreadable
            : Files.TryGetValue(saved, out var text) ? SavedFile.Of(text)
            : SavedFile.Absent;
    }

    // The path under which a file is saved, which the disk may answer to under another.
    private string SavedPathOf(string path)
    {
        if (Files.ContainsKey(path))
        {
            return path;
        }

        var found = Files.Keys.FirstOrDefault(x =>
            (IgnoresNormalization && x.Normalize() == path.Normalize())
            || (IgnoresCase && x.Equals(path, StringComparison.OrdinalIgnoreCase))
        );

        return found ?? path;
    }
}
