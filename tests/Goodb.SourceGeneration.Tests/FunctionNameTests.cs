using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>ORM371: a function of the database (042) takes a name that nothing else of the project has.</summary>
public sealed class FunctionNameTests
{
    private const string Function = "function fold(value: String): String = \"fold\"";

    [Test]
    [Arguments("schema/one.goql", "schema/two.goql")]
    [Arguments("schema/one.goql", "other/two.goql")]
    public async Task A_function_declared_in_two_files_of_a_module_is_reported_at_the_second(
        string one,
        string two
    )
    {
        var result = Run(new(one, $"module app; {Function}"), new(two, $"module app; {Function}"));

        await Assert.That(Reported(result)).IsEquivalentTo(["ORM371"]);
        await Assert.That(Message(result)).Contains("'fold'");
    }

    [Test]
    public async Task A_function_declared_twice_in_a_file_is_reported()
    {
        var result = Run(
            new TestAdditionalText("schema/one.goql", $"module app; {Function}; {Function}")
        );

        await Assert.That(Reported(result)).IsEquivalentTo(["ORM371"]);
    }

    // Whatever order the files are given in, the first by path declares the function and the calls go by it.
    [Test]
    public async Task The_declaration_that_is_reported_is_not_the_one_that_calls_go_by()
    {
        var result = Run(
            new("schema/b.goql", "module app; function fold(value: Int): Int = \"fold\""),
            new("schema/a.goql", $"module app; {Function}; query q() {{ select fold(\"a\") }}")
        );

        await Assert.That(Reported(result)).IsEquivalentTo(["ORM371"]);
    }

    [Test]
    public async Task One_name_in_two_modules_is_accepted()
    {
        var result = Run(
            new("schema/one.goql", $"module app; {Function}"),
            new("schema/two.goql", $"module web; {Function}")
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("query fold() { from a in A select a }")]
    [Arguments("mutation fold(id: Int) { delete A a where a.id == id }")]
    [Arguments("group things { query fold() { from a in A select a } }")]
    public async Task A_function_with_the_name_of_a_unit_of_its_module_is_reported(string unit)
    {
        var result = Run(
            new("schema/one.goql", $"module app; entity A {{ id: Int @primary }} {Function}"),
            new(
                "schema/two.goql",
                $"module app; entity B {{ id: Int @primary }} {unit.Replace(" A ", " B ")}"
            )
        );

        await Assert.That(Reported(result)).Contains("ORM371");
        await Assert.That(Message(result)).Contains("unit");
    }

    [Test]
    public async Task A_function_of_a_module_named_as_the_standard_library_is_reported()
    {
        var result = Run(new TestAdditionalText("schema/one.goql", $"module std; {Function}"));

        await Assert.That(Reported(result)).IsEquivalentTo(["ORM064", "ORM371"]);
    }

    private static IEnumerable<string> Reported(GeneratorDriverRunResult result) =>
        result.Diagnostics.Select(x => x.Id);

    private static string Message(GeneratorDriverRunResult result) =>
        result.Diagnostics.First(x => x.Id == "ORM371").GetMessage(CultureInfo.InvariantCulture);

    private static GeneratorDriverRunResult Run(params TestAdditionalText[] files) =>
        GeneratorTestHarness
            .CreateDriver(files)
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
}
