using System.IO;
using System.Text.RegularExpressions;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What <c>llms.txt</c> shows: a schema with its units, and tables of what to write and what not.</summary>
internal static partial class LlmsText
{
    /// <summary>The type of the application that <c>into</c> names in the examples.</summary>
    public const string Application =
        "namespace Bookshop { public sealed record BookCard(string Title, string Writer); }";

    private static readonly string Text = File.ReadAllText(
            Path.Combine(RepositoryRoot.Folder, "llms.txt")
        )
        .ReplaceLineEndings("\n");

    /// <summary>All of its GoodbQL, which is one module.</summary>
    public static string GoodbQl { get; } =
        string.Join("\n", GoodbQlBlock().Matches(Text).Select(x => x.Groups[1].Value));

    public static IReadOnlyList<LlmsTextRow> Rows { get; } =
    [
        .. RowsOf("What Builds And Is Still Wrong"),
        .. RowsOf("Mistakes To Avoid"),
        .. RowsOf("Coming From An Earlier Version"),
    ];

    private static IEnumerable<LlmsTextRow> RowsOf(string heading)
    {
        var start = Text.IndexOf($"## {heading}\n", StringComparison.Ordinal);
        var end = Text.IndexOf("\n## ", start + 1, StringComparison.Ordinal);

        return Text[start..end]
            .Split('\n')
            .Where(x => x.StartsWith("| ", StringComparison.Ordinal))
            .Skip(2)
            .Select(x => CellBorder().Split(x.Trim()[1..^1]).Select(y => y.Trim()).ToArray())
            .Select(x => new LlmsTextRow(x[0], x[1], x[2]));
    }

    [GeneratedRegex("```goql\\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex GoodbQlBlock();

    [GeneratedRegex(@"(?<!\\)\|")]
    private static partial Regex CellBorder();
}

/// <summary>
/// A row of a table. The code before a dash is a sample, which is compiled; what follows the dash is a remark, which no
/// test reads.
/// </summary>
internal sealed partial record LlmsTextRow(string Wrong, string Right, string Code)
{
    /// <summary>Whether the row says that no code tells its mistake.</summary>
    public bool IsSilent => Code == "none";

    public IReadOnlyList<string> WrongSamples => SamplesOf(Wrong);

    public IReadOnlyList<string> RightSamples => SamplesOf(Right);

    /// <summary>The codes, one for each wrong sample or one for all.</summary>
    public IReadOnlyList<string> Codes => SamplesOf(Code);

    private static IReadOnlyList<string> SamplesOf(string cell) =>
        [
            .. CodeSpan()
                .Matches(cell.Split(" — ")[0])
                .Select(x => x.Groups[1].Value.Replace("\\|", "|", StringComparison.Ordinal)),
        ];

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex CodeSpan();
}
