using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Two generated files of one name, or a name Roslyn does not take, would drop every generated file (CS8785).
/// </summary>
public sealed class SourceNameTests
{
    private const string Schema =
        "module app;\nentity A { id: Int { constraint primary; } n: Int; }\n";

    [Test]
    [Arguments("my_dir/q.goql", "MyDir/q.goql")]
    [Arguments("a.b/q.goql", "a/b/q.goql")]
    [Arguments("s/q.goql", "s/Q.goql")]
    public async Task Query_files_that_come_to_one_name_are_both_generated(
        string first,
        string second
    )
    {
        var result = Run(
            ("s/a.goql", Schema),
            (first, Unit("query q() { from A a select a }")),
            (second, Unit("query r() { from A a select a }"))
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(Sources(result)).Contains(" Q(");
        await Assert.That(Sources(result)).Contains(" R(");
    }

    [Test]
    public async Task Mutation_files_that_come_to_one_name_are_both_generated()
    {
        var result = Run(
            ("s/a.goql", Schema),
            ("my_dir/m.goql", Unit("mutation q(k: Int) { delete A a where a.id == k }")),
            ("MyDir/m.goql", Unit("mutation r(k: Int) { delete A a where a.id == k }"))
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(Sources(result)).Contains(" Q(");
        await Assert.That(Sources(result)).Contains(" R(");
    }

    [Test]
    [Arguments("query q() { from A a select a }")]
    [Arguments("mutation q(k: Int) { delete A a where a.id == k }")]
    public async Task A_file_listed_twice_is_read_once(string unit)
    {
        var result = Run(("s/a.goql", Schema), ("s/q.goql", Unit(unit)), ("s/q.goql", Unit(unit)));

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Groups_of_namespaces_that_differ_in_case_are_both_declared()
    {
        var result = Run(
            ("s/a.goql", Schema),
            ("aB/q.goql", Unit("group g { query q() { from A a select a } }")),
            ("ab/r.goql", Unit("group g { query r() { from A a select a } }"))
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // Both become AppX.A in C#, whatever their tables are called.
    [Test]
    [Arguments("entity A")]
    [Arguments("entity A db(\"other\")")]
    public async Task Entities_of_two_modules_that_come_to_one_type_are_reported(string second)
    {
        var result = Run(
            ("s/a.goql", "module app_x;\nentity A { id: Int { constraint primary; } }"),
            ("s/b.goql", $"module appX;\n{second} {{ id: Int {{ constraint primary; }} }}")
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM131");
    }

    [Test]
    public async Task An_entity_named_like_the_class_of_the_queries_is_reported()
    {
        var result = Run(
            ("s/a.goql", Schema.Replace("entity A", "entity AppQueries", StringComparison.Ordinal)),
            ("s/Binding.goql", Unit("query q() { from AppQueries a select a }"))
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM131");
    }

    [Test]
    [Arguments("s/[x]<y>,`z.goql")]
    [Arguments("s/a*b?c|d;e'f\"g€.goql")]
    [Arguments("s/😀.goql")]
    public async Task A_file_name_that_no_source_file_can_have_is_still_generated(string path)
    {
        var result = Run(("s/a.goql", Schema), (path, Unit("query q() { from A a select a }")));

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(Sources(result)).Contains(" Q(");
    }

    [Test]
    public async Task A_folder_that_no_source_file_can_be_named_after_does_not_take_the_generator_down()
    {
        var result = Run(
            ("s/a.goql", Schema),
            ("<€>/q.goql", Unit("query q() { from A a select a }"))
        );

        await Assert.That(result.Results[0].Exception).IsNull();
    }

    private static string Unit(string unit) => "module app;\n" + unit;

    private static string Sources(GeneratorDriverRunResult result) =>
        string.Concat(result.GeneratedTrees.Select(x => x.ToString()));

    private static GeneratorDriverRunResult Run(params (string Path, string Text)[] files) =>
        GeneratorTestHarness
            .CreateDriver([.. files.Select(x => new TestAdditionalText(x.Path, x.Text))])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
