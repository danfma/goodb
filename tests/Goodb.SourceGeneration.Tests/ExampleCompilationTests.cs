using System.IO;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// The parsers take each file of the examples by itself; only the generator says whether the names in them exist.
public sealed partial class ExampleCompilationTests
{
    [Test]
    public async Task The_examples_of_the_grammars_compile()
    {
        var files = Directory
            .GetFiles(Path.Combine(RepositoryRoot.Folder, "tooling/grammar/examples"), "*.goql")
            .Order(StringComparer.Ordinal)
            .Select(x => new TestAdditionalText(
                $"schema/{Path.GetFileName(x)}",
                File.ReadAllText(x)
            ))
            .ToArray<AdditionalText>();

        // The records that 'into' names belong to the application.
        const string application = """
            namespace Bookshop;

            public sealed record BookCard(string Title, string Writer);

            public sealed record SheetAuthor(string Name);

            public sealed record SheetChapter(int Number, string Heading);

            public sealed record BookSheet(
                string Title,
                SheetAuthor Author,
                System.Collections.Generic.IReadOnlyList<SheetChapter> Chapters);
            """;

        var (generated, problems) = Compile(files, application);

        await Assert.That(files).Count().IsEqualTo(3);

        // An entity, a query and a mutation: without them nothing below would say anything.
        await Assert.That(generated).Contains("partial class Book");
        await Assert.That(generated).Contains("BookPage(");
        await Assert.That(generated).Contains("PlaceOrder(");
        await Assert.That(problems).IsEqualTo("");
    }

    /// <summary>What an agent reads first has to be right: nothing else tells it that an example is wrong.</summary>
    [Test]
    public async Task The_examples_of_llms_txt_compile()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot.Folder, "llms.txt"));
        var goql = string.Join("\n", GoodbQlBlock().Matches(text).Select(x => x.Groups[1].Value));
        var file = new TestAdditionalText("schema/bookshop.goql", goql);

        const string application = """
            namespace Bookshop;

            public sealed record BookCard(string Title, string Writer);
            """;

        var (generated, problems) = Compile([file], application);

        await Assert.That(generated).Contains("partial class Book");
        await Assert.That(generated).Contains("BookPage(");
        await Assert.That(generated).Contains("AddBook(");
        await Assert.That(problems).IsEqualTo("");
    }

    // What the generator says is not among the errors of the C# it writes.
    private static (string Generated, string Problems) Compile(
        AdditionalText[] files,
        string application
    )
    {
        var result = GeneratorTestHarness
            .CreateDriver(files)
            .RunGenerators(CSharpCompilation.Create("Examples"))
            .GetRunResult();

        var problems = result.Diagnostics.Concat(
            GeneratedCodeCompilation.Errors(files, application)
        );

        return (string.Join("\n", result.GeneratedTrees), string.Join("\n", problems));
    }

    [GeneratedRegex("```goql\\r?\\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex GoodbQlBlock();
}
