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
        "from e in (from p in Payment select { p.id; paid = p.amount; reason = null } "
        + "also from r in Refund select { r.id; paid = null; r.reason })";

    // A query in parentheses reads the rows of one that a 'let' names too (107).
    [Test]
    [Arguments(
        "let rows = (from i in Item select { i.id }) from o in Owner select { o.id; v = (from r in |"
    )]
    [Arguments(
        "from o in Owner let rows = (from i in o.items select { i.id }) select { o.id; v = (from r in |"
    )]
    [Arguments(
        "from o in Owner let rows = (from i in o.items select { i.id }) select { o.id; v = count(from r in |"
    )]
    public async Task A_query_in_parentheses_is_offered_the_ones_that_are_named(string query)
    {
        var labels = Asked.Labels(
            "module shop\nentity Owner { id: Int @primary; items: Set<Item> }\nentity Item { id: Int @primary; owner: Owner }\n"
                + $"query q() {{ {query}"
        );

        await Assert.That(labels.Where(x => x == "rows").Count()).IsEqualTo(1);
    }

    [Test]
    [Arguments("Owner", true)]
    [Arguments("Owner?", false)]
    public async Task A_query_in_parentheses_is_offered_the_rows_beyond_a_reference_that_is_always_there(
        string owner,
        bool isOffered
    )
    {
        var labels = Asked.Labels(
            "module shop\nentity Owner { id: Int @primary; items: Set<Item> }\n"
                + $"entity Item {{ id: Int @primary; owner: {owner} }}\n"
                + "query q() { from i in Item let rows = (from o in |"
        );

        await Assert.That(labels.Contains("i.owner.items")).IsEqualTo(isOffered);
    }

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
            Schema + Named + "from e in (from p in Payment select { p.id } |)\n}\n"
        );

        var second = Asked.Labels(
            Schema + Named + "from e in (from p in Payment select { p.id } also |)\n}\n"
        );

        await Assert.That(after).Contains("also");
        await Assert.That(second).Contains("kept");
        await Assert.That(second).Contains("from");
        await Assert.That(second).DoesNotContain("Payment");
    }

    // Feature 128.
    [Test]
    [Arguments("query q() {\n  from p in Payment select { p.id } |\n}\n")]
    [Arguments("query q() {\n  let a = (from p in Payment select { p.id } |)\n}\n")]
    [Arguments("view v {\n  from p in Payment select { p.id } |\n}\n")]
    [Arguments(
        "query q() {\n  from p in Payment select { p.id } also from r in Refund select { r.id } |\n}\n"
    )]
    public async Task Also_is_offered_after_the_select_of_a_query(string unit) =>
        await Assert.That(Asked.Labels(Schema + unit)).Contains("also");

    [Test]
    public async Task A_materialized_list_ends_with_its_rules() =>
        await Assert
            .That(
                Asked.Labels(
                    Schema
                        + "@materialized view v {\n  from p in Payment select { p.id } also from r in Refund select { r.id } |\n}\n"
                )
            )
            .Contains("rules");

    [Test]
    public async Task A_body_goes_on_with_from_and_no_name()
    {
        var labels = Asked.Labels(
            Schema
                + "query q() {\n  let kept = (from r in Refund select { r.id })\n  from p in Payment select { p.id } also |\n}\n"
        );

        await Assert.That(labels).Contains("from");
        await Assert.That(labels).Contains("let");
        await Assert.That(labels).DoesNotContain("kept");
    }
}
