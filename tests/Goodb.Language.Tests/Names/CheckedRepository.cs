using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>A project of the repository as it is, with what a check says of it and of its names.</summary>
internal sealed record RepositoryProject(
    IReadOnlyList<ProjectFile> Files,
    CheckedProject Checked,
    NameIndex Names
);

/// <summary>
/// Every project of the repository, checked once for all the tests that only read what a check says: to check them all
/// costs seconds, and nothing changes a project or its names once they are here.
/// </summary>
internal static class CheckedRepository
{
    private static readonly Lazy<IReadOnlyList<RepositoryProject>> All = new(() =>
        [.. RepositoryProjects.All().Select(CheckedOnce)]
    );

    public static IReadOnlyList<RepositoryProject> Projects => All.Value;

    private static RepositoryProject CheckedOnce(IReadOnlyList<ProjectFile> files)
    {
        var names = new NameIndex();
        var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        return new RepositoryProject(files, project, names);
    }
}
