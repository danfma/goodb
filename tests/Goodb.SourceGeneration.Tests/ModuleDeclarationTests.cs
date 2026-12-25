using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A file declares its module first: the generated namespace and class names come from it.</summary>
public sealed class ModuleDeclarationTests
{
    private const string Entity = "entity Widget { id: Int { constraint primary; } }";

    private const string Query = "query widgets() { from w in Widget select w }";

    private const string Mutation = "mutation add(@id: Int) { insert Widget w { w.id = @id } }";

    [Test]
    [Arguments(Entity)]
    [Arguments($"{Entity}\n{Query}")]
    [Arguments($"{Entity}\n{Mutation}")]
    [Arguments($"{Entity}\ngroup widgets {{ {Query} }}")]
    public async Task File_without_a_module_is_refused_and_breaks_no_generated_code(string goql)
    {
        await Assert.That(Report(goql)).IsEquivalentTo(["ORM095"]);
        await Assert.That(GeneratedCodeCompilation.Errors(goql, "")).IsEmpty();
    }

    [Test]
    [Arguments("")]
    [Arguments("# nothing declared yet\n")]
    public async Task File_that_declares_nothing_needs_no_module(string goql)
    {
        await Assert.That(Report(goql)).IsEmpty();
    }

    [Test]
    public async Task Module_without_a_name_is_only_a_syntax_error()
    {
        await Assert.That(Report("module ;")).DoesNotContain("ORM095");
    }

    private static List<string> Report(string goql) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", goql))
                .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
                .GetRunResult()
                .Diagnostics.Select(x => x.Id),
        ];
}
