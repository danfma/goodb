using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The tables of <c>llms.txt</c> are read by agents that have no other source, so the samples of each row are compiled:
/// what it calls wrong gives the code of the row, or nothing where the row says "none", and what it calls right builds.
/// </summary>
public sealed partial class LlmsTextTableTests
{
    [Test]
    public async Task Each_row_has_its_place()
    {
        var rows = LlmsText.Rows.Select(x => x.Wrong).ToList();
        var places = LlmsTextPlaces.ByRow.Keys.Concat(LlmsTextPlaces.OutsideOfTheBuild);

        await Assert.That(rows).IsNotEmpty();
        await Assert.That(rows).IsEquivalentTo(places);
    }

    [Test]
    [MethodDataSource(nameof(ProvedRows))]
    public async Task A_row_has_a_place_and_a_code_for_each_sample_or_one_for_all(string wrong)
    {
        var row = RowOf(wrong);
        var places = LlmsTextPlaces.ByRow[wrong];
        var samples = Math.Max(row.WrongSamples.Count, row.RightSamples.Count);

        await Assert.That(row.WrongSamples).IsNotEmpty();
        await Assert.That(row.RightSamples).IsNotEmpty();
        await Assert.That(places.Count == 1 || places.Count == samples).IsTrue();

        await Assert
            .That(row.IsSilent || row.Codes.Count == 1 || row.Codes.Count == row.WrongSamples.Count)
            .IsTrue();

        // Without it, the sample would not be in what is compiled.
        await Assert
            .That(places.SelectMany(x => new[] { x.Wrong.Around, x.Right.Around }))
            .All(x => x.Contains('$'));
    }

    [Test]
    [MethodDataSource(nameof(ProvedRows))]
    public async Task What_a_row_calls_wrong_gives_its_code(string wrong)
    {
        var row = RowOf(wrong);

        foreach (var (index, sample) in row.WrongSamples.Index())
        {
            var told = Told(ForSample(LlmsTextPlaces.ByRow[wrong], index).Wrong, sample);

            if (row.IsSilent)
            {
                await Assert.That(string.Join("\n", told)).IsEqualTo("").Because(sample);

                continue;
            }

            await Assert
                .That(told.Select(x => x.Id))
                .Contains(ForSample(row.Codes, index))
                .Because($"{sample}\n{string.Join("\n", told)}");
        }
    }

    [Test]
    [MethodDataSource(nameof(ProvedRows))]
    public async Task What_a_row_calls_right_builds(string wrong)
    {
        foreach (var (index, sample) in RowOf(wrong).RightSamples.Index())
        {
            var told = Told(ForSample(LlmsTextPlaces.ByRow[wrong], index).Right, sample);

            await Assert.That(string.Join("\n", told)).IsEqualTo("").Because(sample);
        }
    }

    public static IEnumerable<string> ProvedRows() =>
        LlmsText.Rows.Select(x => x.Wrong).Except(LlmsTextPlaces.OutsideOfTheBuild);

    private static LlmsTextRow RowOf(string wrong) => LlmsText.Rows.Single(x => x.Wrong == wrong);

    private static T ForSample<T>(IReadOnlyList<T> values, int index) =>
        values.Count == 1 ? values[0] : values[index];

    // The errors and warnings of the generator, and without any, the errors of C#.
    private static IReadOnlyList<Diagnostic> Told(LlmsTextSource source, string sample)
    {
        var code = source.Around.Replace("$", sample, StringComparison.Ordinal);
        var goql = source.Language == LlmsTextLanguage.GoodbQl ? code : "";
        var csharp = source.Language == LlmsTextLanguage.CSharp ? code : "";
        var project = source.Language == LlmsTextLanguage.Project ? code : source.Project;
        var file = new TestAdditionalText("schema/bookshop.goql", $"{LlmsText.GoodbQl}\n{goql}\n");

        var generated = GeneratorTestHarness
            .CreateDriver(PropertiesOf(project), file)
            .RunGenerators(CSharpCompilation.Create("Rows"))
            .GetRunResult()
            .Diagnostics;

        return generated.Length > 0
            ? generated
            : GeneratedCodeCompilation.Errors(
                [file],
                $"{csharp}\n{LlmsText.Application}",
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

    [GeneratedRegex("<(\\w+)>([^<]*)</\\1>")]
    private static partial Regex ProjectProperty();
}
