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
        var root = new DirectoryInfo(AppContext.BaseDirectory);

        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Goodb.slnx")))
        {
            root = root.Parent;
        }

        var files = Directory
            .GetFiles(Path.Combine(root!.FullName, "tooling/grammar/examples"), "*.goql")
            .Order(StringComparer.Ordinal)
            .Select(x => new TestAdditionalText(
                $"schema/{Path.GetFileName(x)}",
                File.ReadAllText(x)
            ))
            .ToArray<AdditionalText>();

        // What the generator says is not among the errors of the C# it writes.
        var reported = GeneratorTestHarness
            .CreateDriver(files)
            .RunGenerators(CSharpCompilation.Create("Examples"))
            .GetRunResult()
            .Diagnostics;

        // The record that 'into' names belongs to the application.
        var errors = GeneratedCodeCompilation.Errors(
            files,
            "namespace Bookshop { public sealed record BookCard(string Title, string Writer); }"
        );

        await Assert.That(files).Count().IsEqualTo(3);
        await Assert.That(string.Join("\n", reported)).IsEqualTo("");
        await Assert.That(string.Join("\n", errors)).IsEqualTo("");
    }
}
