using Goodb.LanguageServer.Logging;
using Goodb.LanguageServer.Projects;
using Goodb.SourceGeneration.Emit;

namespace Goodb.LanguageServer.Storage;

/// <summary>The projects on the file system.</summary>
internal sealed class FileSystemProjectStore(IServerLog log) : IProjectStore
{
    // A project file at the top of a home folder would have the whole of it read.
    private const int MostFolders = 20_000;

    private static readonly EnumerationOptions Everything = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.None,
    };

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
        var projectFile = ProjectFilesOf(folder).Order(StringComparer.Ordinal).FirstOrDefault();
        var projectText = projectFile is null ? null : Read(projectFile).Text;
        var sharedFile = SharedFileOf(folder);
        var sharedText = sharedFile is null ? null : Read(sharedFile).Text;
        var projectName = Path.GetFileNameWithoutExtension(projectFile) ?? string.Empty;

        var properties = BuildProperties.Of(
            new[] { sharedText, projectText }.OfType<string>(),
            projectName
        );

        return new ProjectBuild(
            folder,
            NamingConventions.Parse(properties.ValueOf("GoodbNamingConvention")),
            properties.ValueOf("GoodbMigrationChecks")?.ToLowerInvariant() is not "false",
            properties.ValueOf("RootNamespace") ?? projectName.Replace(' ', '_'),
            ProjectSdk.HasWebAssets(projectText ?? string.Empty),
            sharedFile
        );
    }

    public bool IsFolder(string path) => Directory.Exists(path);

    public IReadOnlyList<string> FilesOf(ProjectBuild project)
    {
        var files = new List<string>();
        var folders = new Queue<VisitedFolder>([RootOf(project.Folder)]);

        for (var left = MostFolders; left > 0 && folders.TryDequeue(out var folder); left--)
        {
            foreach (var entry in EntriesOf(folder.Path))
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

        return [.. files.Where(x => project.RoleOf(x) is not null).Order(StringComparer.Ordinal)];
    }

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

    private static string? SharedFileOf(string folder)
    {
        for (var next = folder; !string.IsNullOrEmpty(next); next = Path.GetDirectoryName(next))
        {
            var path = Path.Combine(next, ProjectBuild.SharedFileName);

            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private string[] ProjectFilesOf(string folder)
    {
        try
        {
            return Directory.GetFiles(folder, ProjectBuild.ProjectFilePattern);
        }
        catch (Exception exception) when (IsAbsence(exception))
        {
            TellOfUnreadable(folder, exception);

            return [];
        }
    }

    private List<FileSystemInfo> EntriesOf(string folder)
    {
        try
        {
            return [.. new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Everything)];
        }
        catch (Exception exception) when (IsAbsence(exception))
        {
            TellOfUnreadable(folder, exception);

            return [];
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

    // Without its files the others may be told of names that they do declare, and nothing else would say why.
    private void TellOfUnreadable(string folder, Exception exception)
    {
        if (exception is not (DirectoryNotFoundException or ArgumentException))
        {
            log.Write($"The files of {folder} cannot be read: {exception.Message}");
        }
    }

    // What is not on the disk yet or any more, may not be read, or has a name that no disk takes.
    private static bool IsAbsence(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException;
}
