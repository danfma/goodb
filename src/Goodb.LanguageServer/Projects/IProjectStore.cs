namespace Goodb.LanguageServer.Projects;

/// <summary>The projects as they are saved.</summary>
internal interface IProjectStore
{
    /// <summary>The nearest folder with a project file, from <paramref name="folder"/> up; none above it, none.</summary>
    ProjectFolder? NearestProject(string folder);

    /// <summary>What the project sets, as far as it is known without its build.</summary>
    ProjectBuild BuildOf(ProjectFolder folder);

    /// <summary>The paths of the files that the build of the project takes, in ordinal order.</summary>
    IReadOnlyList<string> FilesOf(ProjectBuild project);

    bool IsFolder(string path);

    /// <summary>The text of a file; <see langword="null"/> when it is not there or cannot be read.</summary>
    string? Read(string path);
}
