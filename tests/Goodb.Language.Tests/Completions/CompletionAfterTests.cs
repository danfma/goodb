using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Completions of <c>after</c> beside a key of an <c>order by</c> (122).</summary>
public sealed class CompletionAfterTests
{
    private const string Schema = """
        module app

        entity Price {
          id: Int @primary
          since: Int
        }

        """;

    private static IReadOnlyList<string> Labels(string clauses) =>
        Asked.Labels($"{Schema}query q(at: Int?, last: Int?) {{ from p in Price {clauses} }}");

    [Test]
    [Arguments("order by p.since | select p")]
    [Arguments("order by p.since descending | select p")]
    [Arguments("order by p.since after at, p.id descending | select p")]
    public async Task It_comes_after_a_key_and_its_direction(string clauses) =>
        await Assert.That(Labels(clauses)).Contains("after");

    [Test]
    public async Task Its_value_is_a_parameter()
    {
        await Assert
            .That(Labels("order by p.since after | select p"))
            .Contains("at")
            .And.Contains("last");
    }

    [Test]
    public async Task Its_value_is_a_let_before_the_from_too()
    {
        var labels = Asked.Labels(
            $"{Schema}query q(last: Int) {{ let top = last + 1 from p in Price let own = p.since order by p.id after | select p }}"
        );

        await Assert.That(labels).IsEquivalentTo(["top", "last"]);
    }

    [Test]
    [Arguments(
        "from p in Price select { found = (let inner = 1 from o in Price let own = o.since order by o.id after | select { o.id }) }",
        "inner"
    )]
    [Arguments(
        "let outer = last + 1 from p in Price let each = p.since select { found = (let inner = 1 from o in Price order by o.id after | select { o.id }) }",
        "outer,inner"
    )]
    [Arguments(
        "let outer = last + 1 from p in Price select { found = count(from o in Price order by o.id after | take 2) }",
        "outer"
    )]
    public async Task Its_value_is_a_let_before_the_from_of_this_query_or_of_one_around(
        string body,
        string lets
    )
    {
        var labels = Asked.Labels($"{Schema}query q(last: Int) {{ {body} }}");

        await Assert.That(labels).IsEquivalentTo([.. lets.Split(','), "last"]);
    }

    [Test]
    public async Task The_when_comes_after_a_value_and_takes_the_parameters()
    {
        await Assert.That(Labels("order by p.id after last | select p")).Contains("when");

        await Assert
            .That(Labels("order by p.id after last when | select p"))
            .IsEquivalentTo(["at", "last"]);
    }

    [Test]
    public async Task An_order_without_it_takes_no_when() =>
        await Assert.That(Labels("order by p.id | select p")).DoesNotContain("when");
}
