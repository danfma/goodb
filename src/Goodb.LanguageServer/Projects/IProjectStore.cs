namespace Goodb.LanguageServer.Projects;

/// <summary>The projects as they are saved.</summary>
internal interface IProjectStore
{
    /// <summary>The nearest folder with a project file, from <paramref name="folder"/> up; none above it, none.</summary>
    ProjectFolder? NearestProject(string folder);

    /// <summary>What the project sets, as far as it is known without its build.</summary>
    ProjectBuild BuildOf(ProjectFolder folder);

    /// <summary>The files that the build of the project takes.</summary>
    FileListing FilesOf(ProjectBuild project);

    bool IsFolder(string path);

    SavedFile Read(string path);

    /// <summary>Whether the folder of a file lists one under exactly this name.</summary>
    bool Lists(string path);
}
