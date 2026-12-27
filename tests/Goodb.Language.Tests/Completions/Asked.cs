using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Completions;

/// <summary>A completion asked at the <c>|</c> of a file of a small project.</summary>
internal static class Asked
{
    public const string Marker = "|";

    /// <summary>The file beside the one that is asked about.</summary>
    public const string Shop = """
        module shop;

        /// The people that buy.
        entity Customer {
            id: Uuid @primary;
            name: String;
        }
        """;

    public static CompletionList At(string marked, params string[] others) =>
        At(marked, RepositoryProjects.Settings, others);

    public static CompletionList At(string marked, ProjectSettings settings, params string[] others)
    {
        var offset = marked.IndexOf(Marker[0]);
        var text = marked.Remove(offset, 1);

        List<ProjectFile> files =
        [
            new("/sample/a.goql", text),
            .. others.Select((x, i) => new ProjectFile($"/sample/b{i}.goql", x)),
        ];

        var project = ProjectCheck.Run(files, settings);

        return GoodbCompletions.At(
            new CompletionQuestion(
                "/sample/a.goql",
                text,
                settings,
                project,
                path => files.FirstOrDefault(x => x.Path == path)?.Text
            ),
            offset
        );
    }

    public static IReadOnlyList<string> Labels(string marked, params string[] others) =>
        [.. At(marked, others).Items.Select(x => x.Label)];
}
