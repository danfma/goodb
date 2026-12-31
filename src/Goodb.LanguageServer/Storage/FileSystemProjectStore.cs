using Goodb.LanguageServer.Logging;
using Goodb.LanguageServer.Projects;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Projects;

namespace Goodb.LanguageServer.Storage;

/// <summary>The projects on the file system.</summary>
internal sealed class FileSystemProjectStore(IServerLog log) : IProjectStore
{
    // A project file at the top of a home folder would have the whole of it read.
    private const int MostFolders = 20_000;

    private static readonly EnumerationOptions Everything = new()
    {
        // A folder that cannot be listed is told apart from an empty one.
        IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.None,
    };

    // The project files that each folder had when it was last listed: it has them still when it cannot be listed now.
    private readonly Dictionary<string, string[]> _projectFiles = [];

    // What was last said of each project, so that it is said when it is another and not at every read.
    private readonly Dictionary<string, string> _said = [];

    public ProjectFolder? NearestProject(string folder)
    {
        for (var next = folder; !string.IsNullOrEmpty(next); next = Path.GetDirectoryName(next))
        {
            if (ProjectFilesOf(next).Length > 0)
            {
                return ProjectFolder.From(next);
            }
        }

        return null;
    }

    public ProjectBuild BuildOf(ProjectFolder folder)
    {
        var projectFiles = ProjectFilesOf(folder).Order(StringComparer.Ordinal).ToList();
        var projectFile = projectFiles.FirstOrDefault();
        var project = ReadIfAny(projectFile);
        var propertiesFile = NearestAbove(folder, ProjectBuild.SharedPropertiesFileName);
        var sharedProperties = ReadIfAny(propertiesFile);
        var targetsFile = NearestAbove(folder, ProjectBuild.SharedTargetsFileName);
        var targets = ReadIfAny(targetsFile);
        var projectName = Path.GetFileNameWithoutExtension(projectFile) ?? string.Empty;
        var properties = BuildProperties.Of(TextsOf(sharedProperties, project), projectName);

        // As the targets have it: the one of GoodbQL follows that of the SDK when it is not set.
        var takesDefaultItems = !string.Equals(
            properties.ValueOf("EnableDefaultGoodbItems")
                ?? properties.ValueOf("EnableDefaultItems"),
            "false",
            StringComparison.OrdinalIgnoreCase
        );

        // The build reads the shared targets after the project file, so what they say of the databases wins (095).
        var withTargets = BuildProperties.Of(
            TextsOf(sharedProperties, project, targets).Select(BuildProperties.OutsideTargets),
            projectName
        );

        var databases = TargetDatabases.Parse(
            withTargets.ValueOf(TargetDatabases.PropertyName),
            withTargets.ValueOf(TargetDatabases.FormerPropertyName)
        );

        SayLimits(folder, projectFiles, takesDefaultItems);

        return new ProjectBuild(
            folder,
            NamingConventions.Parse(properties.ValueOf("GoodbNamingConvention")),
            MigrationCheckSetting.Parse(properties.ValueOf(MigrationCheckSetting.PropertyName)),
            properties.ValueOf("RootNamespace") ?? projectName.Replace(' ', '_'),
            ProjectSdk.HasWebAssets(project.Text ?? string.Empty),
            propertiesFile,
            takesDefaultItems
        )
        {
            SharedTargetsFile = targetsFile,
            Accessibility = TypeAccessibilities.Parse(
                properties.ValueOf(TypeAccessibilities.PropertyName)
            ),

            Database = databases.Database,

            // Only the build knows a value that depends on something else, or is in a file that is not read here.
            DatabasesProblem =
                databases.Problem == DatabasesProblem.Missing
                && MaySayElsewhere(sharedProperties, project, targets)
                    ? DatabasesProblem.None
                    : databases.Problem,
        };
    }

    private static bool MaySayElsewhere(params SavedFile[] files)
    {
        var texts = TextsOf(files);

        // A former name that only the build knows is its to tell, not a project that says none.
        return files.Any(x => x.IsUnreadable)
            || BuildProperties.AreSilentOn(texts, TargetDatabases.PropertyName)
            || BuildProperties.AreSilentOn(texts, TargetDatabases.FormerPropertyName);
    }

    public bool IsFolder(string path) => Directory.Exists(path);

    public FileListing FilesOf(ProjectBuild project)
    {
        var files = new List<string>();
        var unlisted = new List<string>();
        var folders = new Queue<VisitedFolder>([RootOf(project.Folder)]);

        for (var left = MostFolders; left > 0 && folders.TryDequeue(out var folder); left--)
        {
            var entries = TryList(folder.Path, EntriesIn);

            if (entries is null)
            {
                unlisted.Add(folder.Path);

                continue;
            }

            foreach (var entry in entries)
            {
                if (entry is not DirectoryInfo inner)
                {
                    files.Add(entry.FullName);
                }
                else if (
                    !project.Excludes(inner.Name, folder.IsTopmost)
                    && ChildOf(folder, inner) is { } child
                )
                {
                    folders.Enqueue(child);
                }
            }
        }

        if (folders.Count > 0)
        {
            log.Write(
                $"{project.Folder.Path} has too many folders: the files of {MostFolders} are read, and not the rest"
            );
        }

        return new FileListing(
            [.. files.Where(x => project.RoleOf(x) is not null).Order(StringComparer.Ordinal)],
            unlisted
        );
    }

    public bool Lists(string path) =>
        Path.GetDirectoryName(path) is { } folder
        && TryList(folder, Directory.GetFiles) is { } files
        && files.Any(x =>
            string.Equals(Path.GetFileName(x), Path.GetFileName(path), StringComparison.Ordinal)
        );

    public SavedFile Read(string path)
    {
        try
        {
            return SavedFile.Of(File.ReadAllText(path));
        }
        catch (Exception exception)
            when (exception
                    is FileNotFoundException
                        or DirectoryNotFoundException
                        or ArgumentException
            )
        {
            return SavedFile.Absent;
        }
        catch (Exception exception) when (IsAbsence(exception))
        {
            log.Write($"{path} cannot be read: {exception.Message}");

            return SavedFile.Unreadable;
        }
    }

    private void SayLimits(string folder, List<string> projectFiles, bool takesDefaultItems)
    {
        var limits = new List<string>();

        if (projectFiles.Count > 1)
        {
            var counted = Path.GetFileName(projectFiles[0]);

            limits.Add(
                $"{folder} has {projectFiles.Count} project files: {counted} counts, the first by name"
            );
        }

        if (!takesDefaultItems)
        {
            limits.Add(
                $"{folder}: EnableDefaultGoodbItems is false, so the project is not judged: the files that it lists are not read"
            );
        }

        var said = string.Join('\n', limits);

        if (_said.GetValueOrDefault(folder, string.Empty) == said)
        {
            return;
        }

        _said[folder] = said;
        limits.ForEach(log.Write);
    }

    private SavedFile ReadIfAny(string? path) => path is null ? SavedFile.Absent : Read(path);

    // As MSBuild looks for a file that projects share: the first one, from the folder up.
    private static string? NearestAbove(string folder, string fileName)
    {
        for (var next = folder; !string.IsNullOrEmpty(next); next = Path.GetDirectoryName(next))
        {
            var path = Path.Combine(next, fileName);

            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private string[] ProjectFilesOf(string folder)
    {
        if (TryList(folder, ProjectFilesIn) is not { } files)
        {
            return _projectFiles.GetValueOrDefault(folder, []);
        }

        _projectFiles[folder] = files;

        return files;
    }

    // What is listed of a folder, nothing of one that is not there, and null when it is there and cannot be listed.
    private T[]? TryList<T>(string folder, Func<string, T[]> list)
    {
        try
        {
            return list(folder);
        }
        catch (Exception exception) when (IsAbsence(exception))
        {
            // Without its files the others may be told of names that they do declare, and nothing else would say why.
            if (exception is DirectoryNotFoundException or ArgumentException)
            {
                return [];
            }

            log.Write($"The files of {folder} cannot be read: {exception.Message}");

            return null;
        }
    }

    // Its links are resolved to know one that leads back up. When they cannot be, its files are still found.
    private static VisitedFolder RootOf(ProjectFolder project)
    {
        try
        {
            return VisitedFolder.Of(project);
        }
        catch (Exception exception) when (IsAbsence(exception))
        {
            return new VisitedFolder(project, project, Parent: null);
        }
    }

    private static VisitedFolder? ChildOf(VisitedFolder folder, DirectoryInfo inner)
    {
        try
        {
            return folder.Child(inner);
        }
        catch (Exception exception) when (IsAbsence(exception))
        {
            return null;
        }
    }

    // What is not on the disk yet or any more, may not be read, or has a name that no disk takes.
    private static bool IsAbsence(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException;

    private static string[] ProjectFilesIn(string folder) =>
        Directory.GetFiles(folder, ProjectBuild.ProjectFilePattern);

    private static FileSystemInfo[] EntriesIn(string folder) =>
        [.. new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Everything)];

    private static List<string> TextsOf(params ReadOnlySpan<SavedFile> files)
    {
        var texts = new List<string>();

        foreach (var file in files)
        {
            if (file.Text is { } text)
            {
                texts.Add(text);
            }
        }

        return texts;
    }
}
