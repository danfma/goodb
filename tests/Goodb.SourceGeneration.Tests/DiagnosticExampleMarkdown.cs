using System.Text.RegularExpressions;

namespace Goodb.Testing.Diagnostics;

/// <summary>
/// Shared Markdown parser for diagnostic examples under <c>docs/diagnostics/examples/</c>,
/// used by both Roslyn compile-time verification and functional runtime migration tests.
/// </summary>
internal static partial class DiagnosticExampleMarkdown
{
    public static (
        Dictionary<string, string> Settings,
        IReadOnlyList<CodeFence> ExampleBlocks,
        IReadOnlyList<CodeFence> FixBlocks
    ) Parse(string raw)
    {
        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        var (settings, body) = ReadFrontmatter(normalized);

        var exampleMatch = ExampleHeading().Match(body);
        var fixMatch = FixHeading().Match(body);

        if (!exampleMatch.Success || !fixMatch.Success || fixMatch.Index < exampleMatch.Index)
        {
            throw new InvalidOperationException(
                "Example file must contain '## Example' followed by '## Fix'."
            );
        }

        var exampleSection = body[(exampleMatch.Index + exampleMatch.Length)..fixMatch.Index];
        var fixSection = body[(fixMatch.Index + fixMatch.Length)..];

        return (settings, ExtractFences(exampleSection), ExtractFences(fixSection));
    }

    public static (Dictionary<string, string> Settings, string Body) ReadFrontmatter(string text)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);

        if (!text.StartsWith("---\n", StringComparison.Ordinal))
        {
            return (settings, text);
        }

        var end = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);

        if (end < 0)
        {
            return (settings, text);
        }

        foreach (var line in text[4..end].Split('\n'))
        {
            var trimmed = line.Trim();

            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var colon = trimmed.IndexOf(':');

            if (colon > 0)
            {
                settings[trimmed[..colon].Trim()] = trimmed[(colon + 1)..].Trim();
            }
        }

        return (settings, text[(end + 5)..]);
    }

    private static List<CodeFence> ExtractFences(string markdown)
    {
        var fences = new List<CodeFence>();
        var lines = markdown.Split('\n');
        var i = 0;

        while (i < lines.Length)
        {
            var open = FenceOpen().Match(lines[i]);

            if (!open.Success)
            {
                i += 1;
                continue;
            }

            var marker = open.Groups[1].Value;
            var info = open.Groups[2].Value.Trim();
            var space = info.IndexOf(' ');
            var language = space >= 0 ? info[..space] : info;
            var filename = space >= 0 ? info[(space + 1)..].Trim() : null;
            var body = new List<string>();
            i += 1;

            while (i < lines.Length && !IsFenceClose(lines[i], marker))
            {
                body.Add(lines[i]);
                i += 1;
            }

            fences.Add(new CodeFence(language, filename, string.Join("\n", body) + "\n"));
            i += 1;
        }

        return fences;
    }

    private static bool IsFenceClose(string line, string marker)
    {
        var trimmed = line.TrimEnd();

        return trimmed.Length >= marker.Length && trimmed.All(c => c == marker[0]);
    }

    [GeneratedRegex("^## Example\\s*$", RegexOptions.Multiline)]
    private static partial Regex ExampleHeading();

    [GeneratedRegex("^## Fix\\s*$", RegexOptions.Multiline)]
    private static partial Regex FixHeading();

    [GeneratedRegex("^(`{3,}|~{3,})(.*)$")]
    private static partial Regex FenceOpen();
}

internal sealed record CodeFence(string Language, string? Filename, string Content);
