namespace Goodb.SourceGeneration.Completions;

/// <summary>Completions for queries without <c>from</c> (056).</summary>
public sealed class CompletionRowlessTests
{
    private const string Schema = """
        module shop;

        entity Order {
            id: Uuid @primary;
            total: Decimal;
            open: Bool;
        }

        """;

    [Test]
    public async Task The_start_of_a_query_offers_from_let_and_select()
    {
        var labels = Asked.Labels(Schema + "query q() { | }");

        await Assert.That(labels).Contains("from").And.Contains("let").And.Contains("select");
    }

    [Test]
    public async Task After_a_let_before_select_the_query_offers_let_and_select()
    {
        var labels = Asked.Labels(Schema + "query q() { let all = (from o in Order select o) | }");

        await Assert.That(labels).IsEquivalentTo(["let", "select"]);
    }

    [Test]
    public async Task Inside_select_of_a_rowless_query_into_and_let_and_when_are_offered()
    {
        var afterComposition = Asked.Labels(
            Schema + "query q() { select { total = (from o in Order select o).Count() } | }"
        );

        var insideSubqueryWhere = Asked.Labels(
            Schema
                + "query q(flag: optional Bool) { select (from o in Order where o.open == flag | select o).Count() }"
        );

        var insideSubqueryTake = Asked.Labels(
            Schema
                + "query q(top: optional Int) { select (from o in Order order by o.id take top | select o { id }) }"
        );

        var insideSingleSubquerySelect = Asked.Labels(
            Schema + "query q() { select (from o in Order select o { id } |) }"
        );

        var inCompositionMember = Asked.Labels(
            Schema + "query q() { let all = (from o in Order select o) select { | } }"
        );

        await Assert.That(afterComposition).Contains("into");
        await Assert.That(insideSubqueryWhere).Contains("when");
        await Assert.That(insideSubqueryTake).Contains("when");
        await Assert.That(insideSingleSubquerySelect).Contains("into");
        await Assert.That(inCompositionMember).Contains("all");
    }
}
