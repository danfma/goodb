using System.IO;
using System.Runtime.CompilerServices;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

/// <summary>
/// What the guides show is what the parser takes. Only the parser judges an example here: a guide shows parts of a
/// project, so that the names an example refers to may be declared nowhere in it.
/// </summary>
public sealed class GuideExampleTests
{
    [Test]
    [MethodDataSource(nameof(Guides))]
    public async Task Every_example_of_GoodbQL_is_read(string guide)
    {
        var problems = Examples(guide).SelectMany(x => ProblemsOf(guide, x.Line, x.Text));

        await Assert.That(string.Join("\n", problems)).IsEqualTo(string.Empty);
    }

    // The '.dqls' of before is no name of the language, so no block is to be told apart by it.
    [Test]
    [MethodDataSource(nameof(Guides))]
    public async Task No_example_goes_by_an_earlier_name_of_the_language(string guide)
    {
        var earlier = File.ReadLines(PathOf(guide))
            .Where(x => x.TrimStart().StartsWith("```dql", StringComparison.Ordinal));

        await Assert.That(earlier).IsEmpty();
    }

    // The wrappers of a relationship that 009 removed, and the extension of before '.goql'.
    [Test]
    [MethodDataSource(nameof(Guides))]
    public async Task No_guide_describes_what_is_gone(string guide)
    {
        string[] gone = ["Ref<", "RefSet", "RefList", "RefBag", "RefMap", ".dqls"];

        var lines = File.ReadLines(PathOf(guide))
            .Where(x => gone.Any(word => x.Contains(word, StringComparison.Ordinal)));

        await Assert.That(lines).IsEmpty();
    }

    public static IEnumerable<string> Guides() =>
        [
            "README.md",
            "docs/getting-started.md",
            "docs/guides/schema-basics.md",
            "docs/guides/types-and-constraints.md",
            "docs/guides/references-and-collections.md",
            "docs/guides/custom-types-and-database-features.md",
            "docs/contributing/architecture.md",
            "docs/contributing/design-decisions.md",
        ];

    private static IEnumerable<string> ProblemsOf(string guide, int line, string example)
    {
        var text = example.Contains("module ", StringComparison.Ordinal)
            ? example
            : "module docs\n" + example;

        var names = ProjectNames.Resolve([FileDeclarations.Read(guide, text)]).Files[0];

        var schema = SchemaParser.Parse(
            guide,
            text,
            names.Module,
            SchemaValidator.Takes,
            SchemaValidator.TakesOverEntity
        );

        return schema
            .Diagnostics.Concat(UnitParser.Parse(guide, text, names.Module).Diagnostics)
            .Select(x => $"{guide}:{line}: {x.Descriptor.Id} {string.Join(" | ", x.MessageArgs)}")
            .Distinct();
    }

    // Each block of GoodbQL, with the line where it starts.
    private static List<(int Line, string Text)> Examples(string guide)
    {
        var examples = new List<(int, string)>();
        var lines = File.ReadAllLines(PathOf(guide));

        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Trim() is not ("```goql" or "```dql"))
            {
                continue;
            }

            var block = lines.Skip(i + 1).TakeWhile(x => x.Trim() != "```").ToList();
            examples.Add((i + 1, string.Join("\n", block) + "\n"));
            i += block.Count + 1;
        }

        return examples;
    }

    private static string PathOf(string guide, [CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", guide));
}
