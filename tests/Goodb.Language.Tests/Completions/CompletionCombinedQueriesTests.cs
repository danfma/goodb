using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Feature 098: completion where a source is made of queries.</summary>
public sealed class CompletionCombinedQueriesTests
{
    private const string Schema = """
        module app

        entity Payment {
          id: Int @primary
          amount: Decimal
        }

        entity Refund {
          id: Int @primary
          reason: String?
        }

        """;

    private const string Source =
        "from e in (from p in Payment select { p.id; paid = p.amount; reason = null }) "
        + "also (from r in Refund select { r.id; paid = null; r.reason })";

    [Test]
    [Arguments("query q() {\n  " + Source + "\n  where e.|\n}\n")]
    [Arguments("query q() {\n  " + Source + "\n  order by e.id\n  select { e.| }\n}\n")]
    [Arguments("query q() {\n  select count(" + Source + " where e.|)\n}\n")]
    [Arguments(
        "query q() {\n  let a = (from p in Payment select { p.id; paid = p.amount; reason = null })\n  from e in a\n  where e.|\n}\n"
    )]
    public async Task A_row_offers_what_the_queries_select(string unit)
    {
        var labels = Asked.Labels(Schema + unit);

        await Assert.That(labels).Contains("id");
        await Assert.That(labels).Contains("paid");
        await Assert.That(labels).Contains("reason");
        await Assert.That(labels).DoesNotContain("amount");
    }

    [Test]
    public async Task Also_is_offered_after_a_query_and_then_the_named_ones()
    {
        const string Named = "query q() {\n  let kept = (from r in Refund select { r.id })\n  ";

        var after = Asked.Labels(
            Schema + Named + "from e in (from p in Payment select { p.id }) |\n}\n"
        );

        var second = Asked.Labels(
            Schema + Named + "from e in (from p in Payment select { p.id }) also |\n}\n"
        );

        await Assert.That(after).Contains("also");
        await Assert.That(second).Contains("kept");
        await Assert.That(second).DoesNotContain("Payment");
    }
}
