using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// 002 (T040): the command pipeline caches on an unchanged rerun (incremental, no Compilation/ISymbol
// leaks) — Constitution VI. Mirrors the schema/query cacheability checks.
public sealed class CommandCacheabilityTests
{
    private const string Schema =
        "module catalog;\nentity Widget { id: Uuid { constraint primary; } name: String; quantity: Int; }";
    private const string Commands =
        "module catalog;\nmutation create_widget(@id: Uuid, @name: String, @quantity: Int) { insert Widget w { w.id = @id w.name = @name w.quantity = @quantity } }";

    [Test]
    public async Task Command_pipeline_steps_are_cached_on_unchanged_rerun()
    {
        var compilation = CSharpCompilation.Create("Tests");
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/catalog.goql", Schema),
            new TestAdditionalText("schema/catalog.goql", Commands)
        );

        driver = driver.RunGenerators(compilation);
        driver = driver.RunGenerators(compilation.Clone());

        var trackedSteps = driver.GetRunResult().Results[0].TrackedSteps;
        foreach (var stepName in new[] { "LoadCommandFiles", "ParseCommands" })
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

    [Test]
    public async Task Command_generation_is_deterministic()
    {
        string Run()
        {
            var driver = GeneratorTestHarness.CreateDriver(
                new TestAdditionalText("schema/catalog.goql", Schema),
                new TestAdditionalText("schema/catalog.goql", Commands)
            );
            driver = driver.RunGenerators(CSharpCompilation.Create("Tests"));
            return string.Join(
                "\n",
                driver
                    .GetRunResult()
                    .Results.SelectMany(r => r.GeneratedSources)
                    .Select(s => s.SourceText.ToString())
            );
        }

        await Assert.That(Run()).IsEqualTo(Run());
    }
}
