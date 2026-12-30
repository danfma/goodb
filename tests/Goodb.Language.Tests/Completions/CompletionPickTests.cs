using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Completions of <c>pick n per key</c> (094).</summary>
public sealed class CompletionPickTests
{
    private const string Schema = """
        module app

        entity Price {
          id: Int @primary
          kind: String
          since: Int
        }

        """;

    private static IReadOnlyList<string> Labels(string clauses) =>
        Asked.Labels($"{Schema}query q(size: Int, name: String) {{ from p in Price {clauses} }}");

    [Test]
    public async Task After_an_order_it_comes_after_all_that_is_offered_there()
    {
        var before = Labels("| select p");
        var after = Labels("order by p.since | select p").ToList();

        await Assert.That(before).DoesNotContain("pick");
        await Assert.That(after).Contains("skip").And.Contains("take").And.Contains("descending");
        await Assert.That(after).Contains("where").And.Contains("for update");

        await Assert
            .That(after.IndexOf("pick"))
            .IsGreaterThan(after.IndexOf("take"))
            .And.IsGreaterThan(after.IndexOf("select"))
            .And.IsGreaterThan(after.IndexOf("skip"));
    }

    [Test]
    public async Task Its_count_is_a_parameter_that_is_an_integer()
    {
        var labels = Labels("order by p.since pick | select p");

        await Assert.That(labels).IsEquivalentTo(["size"]);
    }

    [Test]
    public async Task Its_count_is_followed_by_per_and_that_by_a_value_of_the_row()
    {
        await Assert.That(Labels("order by p.since pick 1 | select p")).IsEquivalentTo(["per"]);
        await Assert.That(Labels("order by p.since pick 1 per | select p")).Contains("p");

        await Assert
            .That(Labels("order by p.since pick 1 per p.| select p"))
            .Contains("kind")
            .And.Contains("since");

        await Assert
            .That(Labels("order by p.since pick 1 per p.kind, p.| select p"))
            .Contains("id");
    }

    [Test]
    public async Task After_it_come_the_clauses_of_the_chosen_rows_and_no_lock()
    {
        await Assert
            .That(Labels("order by p.since take 5 pick 1 per p.kind | select p"))
            .Contains("where")
            .And.Contains("order by")
            .And.Contains("skip")
            .And.Contains("take")
            .And.Contains("pick")
            .And.DoesNotContain("group")
            .And.DoesNotContain("for update");
    }
}
