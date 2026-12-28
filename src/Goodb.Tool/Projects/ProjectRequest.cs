namespace Goodb.Tool.Projects;

/// <summary>The options of a command that say which project to read and how to build it.</summary>
/// <param name="Project">A project file or its folder; <see langword="null"/> for the current folder.</param>
/// <param name="NoBuild">Whether to read the assembly that is there.</param>
/// <param name="Configuration">The build configuration, passed on to the build.</param>
/// <param name="Framework">The target framework, passed on to the build.</param>
internal sealed record ProjectRequest(
    string? Project,
    bool NoBuild,
    string? Configuration,
    string? Framework
)
{
    /// <summary>That of a command that takes none of these options.</summary>
    public static ProjectRequest OfCurrentFolder { get; } =
        new(Project: null, NoBuild: false, Configuration: null, Framework: null);

    /// <summary>Whether any of the options was given.</summary>
    public bool IsGiven =>
        Project is not null || NoBuild || Configuration is not null || Framework is not null;
}
