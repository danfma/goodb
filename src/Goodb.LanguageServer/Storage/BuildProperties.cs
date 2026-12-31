using System.Text;
using System.Text.RegularExpressions;

namespace Goodb.LanguageServer.Storage;

/// <summary>
/// The properties that a project sets with plain values, in the files that it is given: its own, the Directory.Build.props
/// above it and, for the databases, the Directory.Build.targets. MSBuild is not run, which would take a second: what
/// depends on a condition, on another property or on another file is not known.
/// </summary>
/// <remarks>The texts are searched, not parsed: an XML parser would add 5 MB to an executable of 6.</remarks>
internal sealed partial class BuildProperties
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
        _texts.Select(x => ValueIn(x, name)).LastOrDefault(x => x is not null)
            is { Length: > 0 } value
            ? value
            : null;

    // A property with a condition has more than its name in its tag. An empty tag still clears an earlier file's value.
    private string? ValueIn(string text, string name)
    {
        var open = "<" + name;
        var limit = text.Length;

        while (limit > 0)
        {
            var start = text.LastIndexOf(open, limit - 1, StringComparison.OrdinalIgnoreCase);

            if (start < 0)
            {
                return null;
            }

            limit = start;

            if (IsInConditionalGroup(text[..start]))
            {
                continue;
            }

            var after = start + open.Length;

            if (after < text.Length && text[after] == '>')
            {
                // MSBuild writes a character as '%3B' too.
                var value = Uri.UnescapeDataString(text[(after + 1)..].Split('<')[0])
                    .Trim()
                    .Replace(ProjectNameProperty, _projectName, StringComparison.OrdinalIgnoreCase);

                return value.Length == 0 || value.Contains("$(", StringComparison.Ordinal)
                    ? string.Empty
                    : value;
            }

            if (IsSelfClosingEnd(text, after))
            {
                return string.Empty;
            }
        }

        return null;
    }

    /// <summary>What the texts of the files that set them say: a later one wins.</summary>
    /// <param name="texts">The files, in the order that the build reads them.</param>
    /// <param name="projectName">The name of the project file, without its extension.</param>
    public static BuildProperties Of(IEnumerable<string> texts, string projectName) =>
        new([.. texts.Select(x => Unconditional(XmlComments.RemovedFrom(x)))], projectName);

    /// <summary>
    /// Whether only the build knows the value of a property that has no plain one here: a file takes another one in, or
    /// the last that names the property gives it under a condition, or a value that is not plain.
    /// </summary>
    /// <param name="texts">The files, in the order that the build reads them.</param>
    /// <param name="name">The property.</param>
    public static bool AreSilentOn(IEnumerable<string> texts, string name)
    {
        var written = texts.Select(XmlComments.RemovedFrom).ToList();

        if (written.Any(x => x.Contains("<Import", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // What follows each tag of the name, which MSBuild reads ignoring case.
        var tag = "<" + Regex.Escape(name) + @"(?=[\s/>])";

        return written
                .Select(x => Regex.Split(x, tag, RegexOptions.IgnoreCase).Skip(1).ToList())
                .LastOrDefault(x => x.Count > 0)
                is { } named
            && named.Any(x => x.StartsWith('>') ? SaysMore(x[1..]) : IsConditional(x));
    }

    /// <summary>
    /// The text without what is in its targets: when one of them runs is not known here, so what it sets is not read.
    /// </summary>
    public static string OutsideTargets(string text) =>
        TargetElement().Replace(XmlComments.RemovedFrom(text), string.Empty);

    private static bool SaysMore(string afterTag) => afterTag.Split('<')[0].Trim().Length > 0;

    // Neither the end of an empty tag nor the rest of a longer name.
    private static bool IsConditional(string afterName) =>
        afterName.Length > 0
        && char.IsWhiteSpace(afterName[0])
        && !IsSelfClosingEnd(afterName, index: 0);

    // What is in a <Choose> is of a <When Condition=…> or of the <Otherwise> of one: conditional all of it.
    public static string Unconditional(string text)
    {
        var kept = new StringBuilder();
        var depth = 0;
        var from = 0;

        foreach (var tag in ChooseTag().Matches(text).Cast<Match>())
        {
            var closes = tag.Value.StartsWith("</", StringComparison.Ordinal);

            if (depth == 0 && !closes)
            {
                kept.Append(text, from, tag.Index - from);
            }

            depth += closes ? -1 : 1;

            if (depth <= 0)
            {
                depth = 0;
                from = tag.Index + tag.Length;
            }
        }

        return depth == 0
            ? kept.Append(text, from, text.Length - from).ToString()
            : kept.ToString();
    }

    private static bool IsSelfClosingEnd(string text, int index)
    {
        var position = index;

        while (position < text.Length && char.IsWhiteSpace(text[position]))
        {
            position++;
        }

        return position + 1 < text.Length && text[position] == '/' && text[position + 1] == '>';
    }

    private static bool IsInConditionalGroup(string before)
    {
        var start = before.LastIndexOf(GroupStart, StringComparison.OrdinalIgnoreCase);

        return start >= 0
            && before[start..]
                .Split('>')[0]
                .Contains("Condition", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(
        @"<Target(\s[^>]*)?(?<!/)>.*?</Target\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline
    )]
    private static partial Regex TargetElement();

    [GeneratedRegex(@"<Choose(\s[^>]*)?>|</Choose\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex ChooseTag();
}
