using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// US1 (T024): the schema pipeline caches on an unchanged rerun (no Compilation/ISymbol leaks).
public sealed class SchemaCacheabilityTests
{
    [Test]
    public async Task Schema_pipeline_steps_are_cached_on_unchanged_rerun()
    {
        const string schema = "module app;\nentity User { id: Uuid @primary; email: String; }";
        var compilation = CSharpCompilation.Create("Tests");
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/app.goql", schema)
        );

        driver = driver.RunGenerators(compilation);
        driver = driver.RunGenerators(compilation.Clone());

        var trackedSteps = driver.GetRunResult().Results[0].TrackedSteps;
        foreach (var stepName in new[] { "LoadDslFiles", "ParseSchema" })
        {
            var allCached = trackedSteps[stepName]
                .SelectMany(step => step.Outputs)
                .All(output =>
                    output.Reason
                        is IncrementalStepRunReason.Cached
                            or IncrementalStepRunReason.Unchanged
                );

            await Assert.That(allCached).IsTrue();
        }
    }

    // 049: what a file takes of another is what changes it: a comment or a unit of one does not parse the other again.
    [Test]
    public async Task Two_files_that_refer_to_each_other_are_read_again_each_for_its_own_change()
    {
        const string academic =
            "module academic;\nentity Menu { id: Int @primary; operator: platform.Operator; }";

        const string platform =
            "module platform;\nentity Operator { id: Int @primary; menus: Set<academic.Menu>; }";

        var compilation = CSharpCompilation.Create("Tests");
        var first = new TestAdditionalText("schema/academic.goql", academic);

        var driver = GeneratorTestHarness.CreateDriver(
            first,
            new TestAdditionalText("schema/platform.goql", platform)
        );

        driver = driver.RunGenerators(compilation);

        driver = driver.ReplaceAdditionalText(
            first,
            new TestAdditionalText(
                "schema/academic.goql",
                academic + "\n# said again\nquery menus() { from m in Menu select m }"
            )
        );

        driver = driver.RunGenerators(compilation);

        var result = driver.GetRunResult();

        var parsed = result
            .Results[0]
            .TrackedSteps["ParseSchema"]
            .SelectMany(step => step.Outputs)
            .Select(output => output.Reason)
            .ToList();

        var sources = result
            .Results[0]
            .TrackedSteps["FirstDeclarations"]
            .SelectMany(step => step.Outputs)
            .Select(output => output.Reason)
            .ToList();

        await Assert.That(result.Diagnostics).IsEmpty();

        await Assert.That(parsed.Count(x => x == IncrementalStepRunReason.Modified)).IsEqualTo(0);

        await Assert.That(sources.Count(x => x == IncrementalStepRunReason.Modified)).IsEqualTo(0);
    }

    // 049: what a file takes of an entity keeps no place of it, nor of its policy or of the call of a default.
    [Test]
    [Arguments("tenant: Int;")]
    [Arguments("tenant: Int; code: String @default(next_code(\"P\"));")]
    public async Task A_line_that_moves_above_a_reached_entity_reads_no_other_file_again(
        string members
    )
    {
        const string academic =
            "module academic;\nsession tenant: Int;\n"
            + "entity Menu { id: Int @primary; operator: platform.Operator; }";

        var platform =
            "module platform;\nsession tenant: Int;\n"
            + "function next_code(prefix: String): String = \"public.next_code\";\n"
            + ""
            + $"entity Operator {{ id: Int @primary; {members} rules {{ postgres::policy(tenant == session::tenant); }} }}";

        var compilation = CSharpCompilation.Create("Tests");
        var second = new TestAdditionalText("schema/platform.goql", platform);

        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/academic.goql", academic),
            second
        );

        driver = driver.RunGenerators(compilation);
        var before = LinkedFirst(driver);

        driver = driver.ReplaceAdditionalText(
            second,
            new TestAdditionalText(
                "schema/platform.goql",
                platform.Replace("@postgres", "# moved\n@postgres")
            )
        );

        driver = driver.RunGenerators(compilation);

        await Assert.That(driver.GetRunResult().Diagnostics).IsEmpty();

        // The model of the file that was not written again.
        await Assert.That(LinkedFirst(driver)).IsEqualTo(before);
    }

    // 049, 055: an edit in a file that a record does not depend on does not regenerate the record's file.
    [Test]
    public async Task Editing_an_unrelated_file_does_not_regenerate_a_record_that_refers_to_another_file()
    {
        const string recordFile = "module app;\nrecord NewShift { venue: Venue; }";
        const string venueFile =
            "module app;\nentity Venue { t: Int; id: Int; rules { primary(t, id); } }";
        const string unrelatedFile =
            "module other;\nentity Note { id: Int @primary; text: String; }";

        var compilation = CSharpCompilation.Create("Tests");
        var unrelated = new TestAdditionalText("schema/unrelated.goql", unrelatedFile);

        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/records.goql", recordFile),
            new TestAdditionalText("schema/venues.goql", venueFile),
            unrelated
        );

        driver = driver.RunGenerators(compilation);
        var before = LinkedFirst(driver);

        driver = driver.ReplaceAdditionalText(
            unrelated,
            new TestAdditionalText(
                "schema/unrelated.goql",
                unrelatedFile + "\nentity Extra { id: Int @primary; }"
            )
        );

        driver = driver.RunGenerators(compilation);
        var result = driver.GetRunResult();

        var firstStep = result.Results[0].TrackedSteps["FirstDeclarations"];
        var recordStep = firstStep.SelectMany(x => x.Outputs).First().Reason;

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(LinkedFirst(driver)).IsEqualTo(before);

        await Assert
            .That(
                recordStep is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged
            )
            .IsTrue();
    }

    // 049, 055: moving a line in the entity's file does not regenerate the record's file either.
    [Test]
    public async Task Moving_a_line_above_the_target_entity_does_not_regenerate_a_record_file()
    {
        const string recordFile = "module app;\nrecord NewShift { venue: Venue; }";
        const string venueFile =
            "module app;\nentity Venue { t: Int; id: Int; rules { primary(t, id); } }";

        var compilation = CSharpCompilation.Create("Tests");
        var venues = new TestAdditionalText("schema/venues.goql", venueFile);

        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/records.goql", recordFile),
            venues
        );

        driver = driver.RunGenerators(compilation);
        var before = LinkedFirst(driver);

        driver = driver.ReplaceAdditionalText(
            venues,
            new TestAdditionalText(
                "schema/venues.goql",
                venueFile.Replace("@primary", "# moved\n@primary")
            )
        );

        driver = driver.RunGenerators(compilation);
        var result = driver.GetRunResult();

        var recordStep = result
            .Results[0]
            .TrackedSteps["FirstDeclarations"]
            .SelectMany(x => x.Outputs)
            .First()
            .Reason;

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(LinkedFirst(driver)).IsEqualTo(before);

        await Assert
            .That(
                recordStep is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged
            )
            .IsTrue();
    }

    private static object LinkedFirst(GeneratorDriver driver) =>
        (
            (System.Collections.IEnumerable)
                driver.GetRunResult().Results[0].TrackedSteps["LinkSchema"][0].Outputs[0].Value
        )
            .Cast<object>()
            .First();
}
