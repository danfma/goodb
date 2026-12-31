using System.IO;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The tables of <c>llms.txt</c> are read by agents that have no other source, so each row is compiled as it is written:
/// what it calls wrong gives the code of the row, or nothing where the row says "none", and what it calls right builds.
/// </summary>
public sealed partial class LlmsTextTableTests
{
    private const string NoCode = "none";

    private static readonly string Text = File.ReadAllText(
        Path.Combine(RepositoryRoot.Folder, "llms.txt")
    );

    private static readonly string Bookshop = string.Join(
        "\n",
        GoodbQlBlock().Matches(Text).Select(x => x.Groups[1].Value)
    );

    private static readonly IReadOnlyList<LlmsTextRow> Rows =
    [
        .. RowsOf("Mistakes To Avoid"),
        .. RowsOf("What Builds And Is Still Wrong"),
        .. RowsOf("Coming From An Earlier Version"),
    ];

    public static IEnumerable<string> ProvedRows() =>
        Rows.Select(x => x.Wrong).Except(LlmsTextPlaces.OutsideOfTheBuild);

    [Test]
    public async Task Each_table_has_rows_and_each_row_has_its_place()
    {
        var rows = Rows.Select(x => x.Wrong).ToList();
        var places = LlmsTextPlaces.ByRow.Keys.Concat(LlmsTextPlaces.OutsideOfTheBuild);

        await Assert.That(rows.Count).IsGreaterThan(50);
        await Assert.That(rows).IsEquivalentTo(places);
    }

    [Test]
    [MethodDataSource(nameof(ProvedRows))]
    public async Task What_a_row_calls_wrong_gives_its_code(string wrong)
    {
        var row = Rows.Single(x => x.Wrong == wrong);
        var samples = SamplesOf(row.Wrong);
        var codes = SamplesOf(row.Codes);

        await Assert.That(samples).IsNotEmpty();

        for (var i = 0; i < samples.Count; i++)
        {
            var told = Told(PlaceAt(row, i).Wrong, samples[i]);

            if (row.Codes == NoCode)
            {
                await Assert.That(string.Join("\n", told)).IsEqualTo("").Because(samples[i]);

                continue;
            }

            await Assert
                .That(told.Select(x => x.Id))
                .Contains(codes[Math.Min(i, codes.Count - 1)])
                .Because($"{samples[i]}\n{string.Join("\n", told)}");
        }
    }

    [Test]
    [MethodDataSource(nameof(ProvedRows))]
    public async Task What_a_row_calls_right_builds(string wrong)
    {
        var row = Rows.Single(x => x.Wrong == wrong);
        var samples = SamplesOf(row.Right);

        await Assert.That(samples).IsNotEmpty();

        for (var i = 0; i < samples.Count; i++)
        {
            var told = Told(PlaceAt(row, i).Right, samples[i]);

            await Assert.That(string.Join("\n", told)).IsEqualTo("").Because(samples[i]);
        }
    }

    private static LlmsTextPlace PlaceAt(LlmsTextRow row, int index)
    {
        var places = LlmsTextPlaces.ByRow[row.Wrong];

        return places[Math.Min(index, places.Count - 1)];
    }

    // The errors and warnings of the generator, and without any, the errors of C#.
    private static IReadOnlyList<Diagnostic> Told(LlmsTextSource source, string sample)
    {
        var code = source.Around.Replace("$", sample, StringComparison.Ordinal);

        var goql = source.Language switch
        {
            LlmsTextLanguage.GoodbQl => $"{Bookshop}\n{code}\n",
            _ => Bookshop,
        };

        var csharp = source.Language == LlmsTextLanguage.CSharp ? code : "";
        var project = source.Language == LlmsTextLanguage.Project ? code : source.Project;
        var file = new TestAdditionalText("schema/bookshop.goql", goql);

        var generated = GeneratorTestHarness
            .CreateDriver(PropertiesOf(project), file)
            .RunGenerators(CSharpCompilation.Create("Rows"))
            .GetRunResult()
            .Diagnostics;

        if (generated.Length > 0)
        {
            return generated;
        }

        return GeneratedCodeCompilation.Errors(
            [file],
            $"{csharp}\n{LlmsTextPlaces.Application}",
            PropertiesOf(project)
        );
    }

    // As the targets of the package hand them over.
    private static Dictionary<string, string> PropertiesOf(string project) =>
        ProjectProperty()
            .Matches(project)
            .ToDictionary(
                x =>
                    x.Groups[1].Value == "GoodbDatabases"
                        ? TestOptionsProvider.Databases
                        : $"build_property.{x.Groups[1].Value}",
                x => x.Groups[2].Value.Replace(';', '|')
            );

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

    // What follows the dash is a remark.
    private static IReadOnlyList<string> SamplesOf(string cell) =>
        [
            .. CodeSpan()
                .Matches(cell.Split(" — ")[0])
                .Select(x => x.Groups[1].Value.Replace("\\|", "|", StringComparison.Ordinal)),
        ];

    [GeneratedRegex("```goql\\r?\\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex GoodbQlBlock();

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"(?<!\\)\|")]
    private static partial Regex CellBorder();

    [GeneratedRegex("<(\\w+)>([^<]*)</\\1>")]
    private static partial Regex ProjectProperty();

    private sealed record LlmsTextRow(string Wrong, string Right, string Codes);
}
