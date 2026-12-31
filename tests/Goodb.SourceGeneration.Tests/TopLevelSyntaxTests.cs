using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Both parsers read every file; what is wrong outside a declaration is said once.</summary>
public sealed class TopLevelSyntaxTests
{
    private const string Entity = "entity A { id: Int @primary }\n";

    [Test]
    [Arguments("module ;\n" + Entity)]
    [Arguments("module\n" + Entity)]
    [Arguments("module app; foo\n" + Entity)]
    [Arguments("module app\nfoo\n" + Entity)]
    [Arguments("module app\nfoo bar baz\n" + Entity)]
    [Arguments("module app\n" + Entity + "foo")]
    [Arguments("module app\n{ }\n" + Entity)]
    [Arguments("module app\n" + Entity + "{ }")]
    [Arguments("module app;\n;\n" + Entity)]
    [Arguments("module app\nabstract foo\n" + Entity)]
    public async Task One_mistake_is_one_error(string goql)
    {
        var diagnostics = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", goql))
            .RunGenerators(CSharpCompilation.Create("Test"))
            .GetRunResult()
            .Diagnostics;

        await Assert
            .That(diagnostics.Select(x => x.Id))
            .IsEquivalentTo(["ORM001"])
            .Because(
                string.Join(
                    " | ",
                    diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture))
                )
            );
    }

    [Test]
    public async Task Module_and_entity_on_one_line_without_semicolon_is_one_ORM655()
    {
        var diagnostics = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app " + Entity))
            .RunGenerators(CSharpCompilation.Create("Test"))
            .GetRunResult()
            .Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM655"]);
    }

    [Test]
    public async Task A_loose_word_is_told_what_a_file_may_declare()
    {
        var diagnostic = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText("schema/app.goql", "module app\nenitty A { }\n" + Entity)
            )
            .RunGenerators(CSharpCompilation.Create("Test"))
            .GetRunResult()
            .Diagnostics.Single();

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains(
                "'entity', 'abstract entity', 'external entity', 'view', 'external view', 'scalar', 'query', 'stream query', 'mutation' or 'group'"
            );
    }
}
