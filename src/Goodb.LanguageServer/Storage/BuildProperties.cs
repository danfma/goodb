namespace Goodb.LanguageServer.Storage;

/// <summary>
/// The properties that a project sets with plain values, in its own file or in the Directory.Build.props above it. MSBuild is
/// not run, which would take a second: what depends on a condition, on another property or on another file is not known.
/// </summary>
/// <remarks>The texts are searched, not parsed: an XML parser would add 5 MB to an executable of 6.</remarks>
internal sealed class BuildProperties
{
    private const string GroupStart = "<PropertyGroup";

    private const string ProjectNameProperty = "$(MSBuildProjectName)";

    private readonly IReadOnlyList<string> _texts;
    private readonly string _projectName;

    private BuildProperties(IReadOnlyList<string> texts, string projectName)
    {
        _texts = texts;
        _projectName = projectName;
    }

    /// <summary>
    /// The value of a property; <see langword="null"/> when none is known, or it is empty. The one other property that a
    /// value may name is <c>MSBuildProjectName</c>.
    /// </summary>
    public string? ValueOf(string name) =>
        _texts.Select(x => ValueIn(x, name)).LastOrDefault(x => x is not null);

    /// <summary>What the texts of the files that set them say: a later one wins.</summary>
    /// <param name="texts">The files, in the order that the build reads them.</param>
    /// <param name="projectName">The name of the project file, without its extension.</param>
    public static BuildProperties Of(IEnumerable<string> texts, string projectName) =>
        new([.. texts.Select(XmlComments.RemovedFrom)], projectName);

    // A property with a condition has more than its name in its tag.
    private string? ValueIn(string text, string name)
    {
        var tag = $"<{name}>";
        var start = text.LastIndexOf(tag, StringComparison.OrdinalIgnoreCase);

        while (start >= 0 && IsInConditionalGroup(text[..start]))
        {
            start = text[..start].LastIndexOf(tag, StringComparison.OrdinalIgnoreCase);
        }

        if (start < 0)
        {
            return null;
        }

        var value = text[(start + tag.Length)..]
            .Split('<')[0]
            .Trim()
            .Replace(ProjectNameProperty, _projectName, StringComparison.OrdinalIgnoreCase);

        return value.Length == 0 || value.Contains("$(", StringComparison.Ordinal) ? null : value;
    }

    private static bool IsInConditionalGroup(string before)
    {
        var start = before.LastIndexOf(GroupStart, StringComparison.OrdinalIgnoreCase);

        return start >= 0
            && before[start..]
                .Split('>')[0]
                .Contains("Condition", StringComparison.OrdinalIgnoreCase);
    }
}
