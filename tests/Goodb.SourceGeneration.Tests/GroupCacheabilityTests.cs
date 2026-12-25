using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 022: the declarations of the groups depend on names alone, so editing a body does not redo them.
public sealed class GroupCacheabilityTests
{
    private const string Before = """
        module shop;

        group products {
          query by_id(@id: Int) {
            from p in Product
            where p.id == @id
            select p
          }
        }

        entity Category {
          id: Int { constraint primary; }
        }

        entity Product {
          id: Int { constraint primary; }
          category: Category;
        }
        """;

    // A line added to a body moves everything declared below it.
    [Test]
    public async Task Editing_the_body_of_a_unit_reruns_nothing_of_the_groups()
    {
        var after = Before.Replace("where p.id == id", "where p.id == id\n\n");
        var file = new TestAdditionalText("schema/shop.goql", Before);
        var compilation = CSharpCompilation.Create("Tests");

        var driver = GeneratorTestHarness.CreateDriver(file).RunGenerators(compilation);

        var rerun = driver
            .ReplaceAdditionalText(file, new TestAdditionalText("schema/shop.goql", after))
            .RunGenerators(compilation);

        var reasons = rerun
            .GetRunResult()
            .Results[0]
            .TrackedSteps["GroupInputs"]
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
}
