using System.Globalization;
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
    private const string Schema = "module app\nentity A { id: Int @primary; n: Int }\n";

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
            (first, Unit("query q() { from a in A select a }")),
            (second, Unit("query r() { from a in A select a }"))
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
    [Arguments("query q() { from a in A select a }")]
    [Arguments("mutation q(k: Int) { delete A a where a.id == k }")]
    public async Task A_file_listed_twice_is_read_once(string unit)
    {
        var result = Run(("s/a.goql", Schema), ("s/q.goql", Unit(unit)), ("s/q.goql", Unit(unit)));

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // Only a broken build gives one path two contents.
    [Test]
    [Arguments("query q() { from a in A select a }", "query r() { from a in A select a }")]
    [Arguments(
        "mutation q(k: Int) { delete A a where a.id == k }",
        "mutation r(k: Int) { delete A a where a.id == k }"
    )]
    [Arguments("entity B { id: Int @primary }", "entity C { id: Int @primary }")]
    public async Task One_path_with_two_contents_is_one_file_the_first(string first, string second)
    {
        var result = Run(
            ("s/a.goql", Schema),
            ("s/q.goql", Unit(first)),
            ("s/q.goql", Unit(second))
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Sources(result)).Contains(first.Contains('B') ? "class B" : " Q(");
        await Assert.That(Sources(result)).DoesNotContain(first.Contains('B') ? "class C" : " R(");
    }

    [Test]
    public async Task Groups_of_namespaces_that_differ_in_case_are_both_declared()
    {
        var result = Run(
            ("s/a.goql", Schema),
            ("aB/q.goql", Unit("group g { query q() { from a in A select a } }")),
            ("ab/r.goql", Unit("group g { query r() { from a in A select a } }"))
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // Both become AppX.A in C#, whatever their tables are called.
    [Test]
    [Arguments("")]
    [Arguments("@table(\"other\")")]
    public async Task Entities_of_two_modules_that_come_to_one_type_are_reported(string second)
    {
        var result = Run(
            ("s/a.goql", "module app_x\nentity A { id: Int @primary }"),
            ("s/b.goql", $"module appX\n{second} entity A {{ id: Int @primary; }}")
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM131");
    }

    [Test]
    public async Task An_entity_named_like_the_class_of_the_queries_is_reported()
    {
        var result = Run(
            ("s/a.goql", Schema.Replace("entity A", "entity AppQueries", StringComparison.Ordinal)),
            ("s/Binding.goql", Unit("query q() { from a in AppQueries select a }"))
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM131");
    }

    // The record of the values of the session is named after its module, and is declared by no file (#110).
    [Test]
    [Arguments("entity AppSessionValues { id: Int @primary }", "the entity 'AppSessionValues'")]
    [Arguments("record AppSessionValues { id: Int }", "the record 'AppSessionValues'")]
    public async Task A_type_named_like_the_record_of_the_session_is_reported(
        string declaration,
        string described
    )
    {
        var result = Run(
            ("s/a.goql", $"{Schema}\nsession tenant_id: Uuid"),
            ("s/b.goql", $"module app\n{declaration}")
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM131"]);
        await Assert.That(result.Diagnostics[0].Location.GetLineSpan().Path).IsEqualTo("s/b.goql");

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains($"the record of the session values of the module 'app' and {described}");

        await Assert
            .That(result.GeneratedTrees.Select(x => Path.GetFileName(x.FilePath)))
            .Contains("S.App.A.g.cs");
    }

    // Two types of C#, whose files would have one name.
    [Test]
    public async Task An_entity_that_differs_from_the_record_of_the_session_in_case_alone_is_generated()
    {
        var result = Run(
            (
                "s/a.goql",
                "module app\nsession tenant_id: Uuid\nentity Appsessionvalues { id: Int @primary }"
            )
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();

        await Assert
            .That(result.GeneratedTrees.Any(x => x.ToString().Contains("record AppSessionValues")))
            .IsTrue();

        await Assert
            .That(result.GeneratedTrees.Any(x => x.ToString().Contains("class Appsessionvalues")))
            .IsTrue();
    }

    [Test]
    public async Task Two_modules_whose_records_of_the_session_come_to_one_type_are_reported()
    {
        var result = Run(
            ("s/a.goql", "module app_x\nsession tenant_id: Uuid\nentity A { id: Int @primary }"),
            ("s/b.goql", "module appX\nsession tenant_id: Uuid\nentity B { id: Int @primary }")
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM131"]);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(
                "the record of the session values of the module 'app_x' and the record of the session values of the module 'appX'"
            );
    }

    // The binding of the entity and the queries of the file come to one name, out of one file.
    [Test]
    public async Task One_file_that_comes_to_one_name_twice_is_still_generated()
    {
        var result = Run(
            (
                "s/Binding.goql",
                Schema.Replace("entity A", "entity AppQueries", StringComparison.Ordinal)
                    + "query q() { from a in AppQueries select a }"
            )
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM131");
    }

    [Test]
    public async Task Editing_the_body_of_a_unit_claims_no_other_names()
    {
        var file = new TestAdditionalText("s/q.goql", Unit("query q() { from a in A select a }"));
        var compilation = CSharpCompilation.Create("Tests");

        var driver = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("s/a.goql", Schema), file)
            .RunGenerators(compilation);

        var rerun = driver
            .ReplaceAdditionalText(
                file,
                new TestAdditionalText(
                    "s/q.goql",
                    Unit("query q() { from a in A order by a.n select a }")
                )
            )
            .RunGenerators(compilation);

        var reasons = rerun
            .GetRunResult()
            .Results[0]
            .TrackedSteps["SharedFileNames"]
            .SelectMany(x => x.Outputs)
            .Select(x => x.Reason);

        await Assert
            .That(
                reasons.All(x =>
                    x is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged
                )
            )
            .IsTrue();
    }

    [Test]
    [Arguments("s/[x]<y>,`z.goql")]
    [Arguments("s/a*b?c|d;e'f\"g€.goql")]
    [Arguments("s/😀.goql")]
    public async Task A_file_name_that_no_source_file_can_have_is_still_generated(string path)
    {
        var result = Run(("s/a.goql", Schema), (path, Unit("query q() { from a in A select a }")));

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(Sources(result)).Contains(" Q(");
    }

    [Test]
    public async Task A_folder_that_no_source_file_can_be_named_after_does_not_take_the_generator_down()
    {
        var result = Run(
            ("s/a.goql", Schema),
            ("<€>/q.goql", Unit("query q() { from a in A select a }"))
        );

        await Assert.That(result.Results[0].Exception).IsNull();
    }

    private static string Unit(string unit) => "module app\n" + unit;

    private static string Sources(GeneratorDriverRunResult result) =>
        string.Concat(result.GeneratedTrees.Select(x => x.ToString()));

    private static GeneratorDriverRunResult Run(params (string Path, string Text)[] files) =>
        GeneratorTestHarness
            .CreateDriver([.. files.Select(x => new TestAdditionalText(x.Path, x.Text))])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
