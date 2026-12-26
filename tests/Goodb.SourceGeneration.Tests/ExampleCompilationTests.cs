using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// The parsers take each file of the examples by itself; only the generator says whether the names in them exist.
public sealed class ExampleCompilationTests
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

        // What the generator says is not among the errors of the C# it writes.
        var result = GeneratorTestHarness
            .CreateDriver(files)
            .RunGenerators(CSharpCompilation.Create("Examples"))
            .GetRunResult();

        var generated = string.Join("\n", result.GeneratedTrees);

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

        var errors = GeneratedCodeCompilation.Errors(files, application);

        await Assert.That(files).Count().IsEqualTo(3);

        // An entity, a query and a mutation: without them nothing below would say anything.
        await Assert.That(generated).Contains("partial class Book");
        await Assert.That(generated).Contains("BookPage(");
        await Assert.That(generated).Contains("PlaceOrder(");
        await Assert.That(string.Join("\n", result.Diagnostics)).IsEqualTo("");
        await Assert.That(string.Join("\n", errors)).IsEqualTo("");
    }
}
