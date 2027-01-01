using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Feature 107: a <c>let</c> before <c>from</c> is offered what it can read, which is no row of that <c>from</c>.</summary>
public sealed class CompletionLetBeforeFromTests
{
    private const string Schema = """
        module app
        function rate(day: Date): Decimal = "rate"
        entity Customer { id: Int @primary; sales: Set<Sale>(owner: customer) }
        entity Sale { id: Int @primary; customer: Customer; amount: Decimal }

        """;

    [Test]
    [Arguments(
        "query q(first: Int) { let one = 1; let two = | from s in Sale select { s.id; two } }"
    )]
    [Arguments(
        "query q(first: Int) { let one = 1; let two = one + |; from s in Sale select { s.id; two } }"
    )]
    public async Task Its_value_offers_no_row(string unit)
    {
        var labels = Asked.Labels(Schema + unit);

        await Assert.That(labels).Contains("one").And.Contains("first").And.Contains("rate");
        await Assert.That(labels).DoesNotContain("s");
        await Assert.That(labels).DoesNotContain("two");
    }

    [Test]
    public async Task In_parentheses_it_offers_the_rows_around_them_alone()
    {
        var labels = Asked.Labels(
            Schema
                + "query q() { from c in Customer select { c.id; n = count(let v = | from o in c.sales where o.id > v) } }"
        );

        await Assert.That(labels).Contains("c");
        await Assert.That(labels).DoesNotContain("o");
    }

    [Test]
    [Arguments("query q() { let one = 1; from s in Sale where s.id > | select { s.id } }")]
    [Arguments(
        "query q() { let one = 1; from s in Sale select { s.id; n = count(from o in Sale where o.id > |) } }"
    )]
    [Arguments(
        "query q() { from s in Sale select { s.id; n = count(let one = 1 from o in Sale where o.id > |) } }"
    )]
    [Arguments(
        "query q() { from s in Sale select { s.id; rows = (let one = 1 from o in Sale select { o.id; n = | }) } }"
    )]
    [Arguments("view Part { let one = 1; from s in Sale select { s.id; n = | } }")]
    public async Task What_comes_after_reads_it(string unit) =>
        await Assert.That(Asked.Labels(Schema + unit)).Contains("one").And.Contains("s");

    [Test]
    [Arguments("query q() { let one = 1; | }")]
    [Arguments("view Part { let one = 1; | }")]
    public async Task A_from_may_follow_it(string unit) =>
        await Assert.That(Asked.Labels(Schema + unit)).Contains("from").And.Contains("let");

    [Test]
    public async Task Only_a_query_follows_it_in_parentheses() =>
        await Assert
            .That(
                Asked.Labels(
                    Schema
                        + "query q() { from s in Sale select { s.id; n = count(let one = 1; | ) } }"
                )
            )
            .Contains("from")
            .And.Contains("let");
}
