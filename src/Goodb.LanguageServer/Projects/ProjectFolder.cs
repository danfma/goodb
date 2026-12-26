namespace Goodb.LanguageServer.Projects;

/// <summary>The folder of a project file.</summary>
internal readonly record struct ProjectFolder
{
    private ProjectFolder(string path) => Path = path;

    public string Path { get; }

    public static ProjectFolder From(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        return new ProjectFolder(path);
    }

    public static implicit operator string(ProjectFolder self) => self.Path;
}
