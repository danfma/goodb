namespace Goodb.LanguageServer.Storage;

/// <summary>
/// The properties that a project sets with plain values, in its own file or in the Directory.Build.props above it. MSBuild is
/// not run, which would take a second: what depends on a condition, on another property or on another file is not known.
/// </summary>
/// <remarks>The texts are searched, not parsed: an XML parser would add 5 MB to an executable of 6.</remarks>
internal sealed class BuildProperties
{
    private const string GroupStart = "<PropertyGroup";
    private const string CommentStart = "<!--";
    private const string CommentEnd = "-->";

    private readonly IReadOnlyList<string> _texts;

    private BuildProperties(IReadOnlyList<string> texts) => _texts = texts;

    /// <summary>The value of a property; <see langword="null"/> when none is known.</summary>
    public string? ValueOf(string name) =>
        _texts.Select(x => ValueIn(x, name)).LastOrDefault(x => x is not null);

    /// <summary>What the texts of the files that set them say: a later one wins.</summary>
    public static BuildProperties Of(IEnumerable<string> texts) =>
        new([.. texts.Select(WithoutComments)]);

    // A property with a condition has more than its name in its tag.
    private static string? ValueIn(string text, string name)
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

        var value = text[(start + tag.Length)..].Split('<')[0].Trim();

        return value.Contains("$(", StringComparison.Ordinal) ? null : value;
    }

    private static bool IsInConditionalGroup(string before)
    {
        var start = before.LastIndexOf(GroupStart, StringComparison.OrdinalIgnoreCase);

        return start >= 0
            && before[start..]
                .Split('>')[0]
                .Contains("Condition", StringComparison.OrdinalIgnoreCase);
    }

    private static string WithoutComments(string text)
    {
        var parts = text.Split(CommentStart);

        return parts[0]
            + string.Concat(parts[1..].Select(x => x.Split(CommentEnd, 2).ElementAtOrDefault(1)));
    }
}
