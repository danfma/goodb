using System.Text.RegularExpressions;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// Reads a runtime diagnostic example (<c>verify: runtime</c>) from <c>docs/diagnostics/examples/</c>
/// so functional tests execute the exact migration, schema, and SQL blocks shown to users.
/// </summary>
internal sealed partial class RuntimeDiagnosticExampleFile
{
    private static readonly string ExamplesFolder = Path.Combine(
        Repository.Root,
        "docs",
        "diagnostics",
        "examples"
    );

    private RuntimeDiagnosticExampleFile(
        string id,
        IReadOnlyDictionary<string, string> exampleFiles,
        IReadOnlyList<string> exampleSql,
        string exampleOutput,
        IReadOnlyDictionary<string, string> fixFiles,
        IReadOnlyList<string> fixSql
    )
    {
        Id = id;
        ExampleFiles = exampleFiles;
        ExampleSql = exampleSql;
        ExampleOutput = exampleOutput;
        FixFiles = fixFiles;
        FixSql = fixSql;
    }

    public string Id { get; }

    public IReadOnlyDictionary<string, string> ExampleFiles { get; }

    public IReadOnlyList<string> ExampleSql { get; }

    public string ExampleOutput { get; }

    public IReadOnlyDictionary<string, string> FixFiles { get; }

    public IReadOnlyList<string> FixSql { get; }

    public string ExampleFile(string relativePath) => ExampleFiles[relativePath];

    public string FixFile(string relativePath) => FixFiles[relativePath];

    public static RuntimeDiagnosticExampleFile Load(string id)
    {
        var path = Path.Combine(ExamplesFolder, $"{id}.md");
        var raw = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        var (settings, body) = ReadFrontmatter(raw);

        if (settings.GetValueOrDefault("verify") != "runtime")
        {
            throw new InvalidOperationException($"{id}.md is not marked 'verify: runtime'.");
        }

        var exampleMatch = ExampleHeading().Match(body);
        var fixMatch = FixHeading().Match(body);

        if (!exampleMatch.Success || !fixMatch.Success || fixMatch.Index < exampleMatch.Index)
        {
            throw new InvalidOperationException(
                $"{id}.md must contain '## Example' followed by '## Fix'."
            );
        }

        var exampleFences = ExtractFences(
            body[(exampleMatch.Index + exampleMatch.Length)..fixMatch.Index]
        );

        var fixFences = ExtractFences(body[(fixMatch.Index + fixMatch.Length)..]);

        var exampleOutput = exampleFences
            .Single(x => x.Language == "text" && x.Filename is null)
            .Content.Trim();

        return new RuntimeDiagnosticExampleFile(
            id,
            NamedFiles(exampleFences),
            SqlBlocks(exampleFences),
            exampleOutput,
            NamedFiles(fixFences),
            SqlBlocks(fixFences)
        );
    }

    public static IReadOnlyList<string> DiscoverRuntimeIds()
    {
        var ids = new List<string>();

        foreach (
            var path in Directory.GetFiles(ExamplesFolder, "ORM*.md").Order(StringComparer.Ordinal)
        )
        {
            var raw = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
            var (settings, _) = ReadFrontmatter(raw);

            if (settings.GetValueOrDefault("verify") == "runtime")
            {
                ids.Add(Path.GetFileNameWithoutExtension(path));
            }
        }

        return ids;
    }

    private static Dictionary<string, string> NamedFiles(List<CodeFence> fences)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var fence in fences)
        {
            if (fence.Filename is not null)
            {
                result[fence.Filename] = fence.Content;
            }
        }

        return result;
    }

    private static List<string> SqlBlocks(List<CodeFence> fences) =>
        [.. fences.Where(x => x.Language == "sql").Select(x => x.Content)];

    private static (Dictionary<string, string> Settings, string Body) ReadFrontmatter(string text)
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

    private sealed record CodeFence(string Language, string? Filename, string Content);
}
