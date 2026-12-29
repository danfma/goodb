using Goodb.Testing.Diagnostics;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// Reads a runtime diagnostic example (<c>verify: runtime</c>) from <c>docs/diagnostics/examples/</c>
/// so functional tests execute the exact migration, schema, and SQL blocks shown to users.
/// </summary>
internal sealed class RuntimeDiagnosticExampleFile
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
        var (settings, exampleFences, fixFences) = DiagnosticExampleMarkdown.Parse(
            File.ReadAllText(path)
        );

        if (settings.GetValueOrDefault("verify") != "runtime")
        {
            throw new InvalidOperationException($"{id}.md is not marked 'verify: runtime'.");
        }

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
            var (settings, _) = DiagnosticExampleMarkdown.ReadFrontmatter(raw);

            if (settings.GetValueOrDefault("verify") == "runtime")
            {
                ids.Add(Path.GetFileNameWithoutExtension(path));
            }
        }

        return ids;
    }

    private static Dictionary<string, string> NamedFiles(IReadOnlyList<CodeFence> fences)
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

    private static List<string> SqlBlocks(IReadOnlyList<CodeFence> fences) =>
        [.. fences.Where(x => x.Language == "sql").Select(x => x.Content)];
}
