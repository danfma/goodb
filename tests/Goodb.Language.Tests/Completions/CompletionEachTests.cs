namespace Goodb.SourceGeneration.Completions;

/// <summary>Completions of <c>collection.each.member</c> in the four functions that take it (087).</summary>
public sealed class CompletionEachTests
{
    private const string Schema = """
        module shop

        entity Customer {
            id: Int @primary
            name: String
            orders: Set<Order>
        }

        entity Order {
            id: Int @primary
            customer: Customer
            code: String
            total: Decimal
            paid: Bool
        }

        """;

    [Test]
    [Arguments("sum", "each,each.id,each.total")]
    [Arguments("average", "each,each.id,each.total")]
    [Arguments("min", "each,each.code,each.id,each.total")]
    [Arguments("max", "each,each.code,each.id,each.total")]
    [Arguments("count", "")]
    [Arguments("any", "")]
    [Arguments("all", "")]
    public async Task After_a_collection_each_is_offered_with_the_members_that_the_function_takes(
        string function,
        string expected
    )
    {
        var body = $"from c in Customer select {{ v = {function}(c.orders.|) }}";

        await Assert.That(Offered(body)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("sum", "id,total")]
    [Arguments("max", "code,id,total")]
    [Arguments("count", "")]
    public async Task After_each_only_those_members_are_offered(string function, string expected)
    {
        var body = $"from c in Customer select {{ v = {function}(c.orders.each.|) }}";

        await Assert.That(Offered(body)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("from o in Order group o by o.customer into g select { v = sum(g.|) }")]
    [Arguments(
        "from o in Order group { o.id; o.total } by o.customer into g select { v = sum(g.|) }"
    )]
    public async Task A_group_offers_its_keys_beside_each(string body)
    {
        await Assert.That(Offered(body)).IsEqualTo("customer,each,each.id,each.total");
    }

    // Feature 106: what an extension computes of the item is taken as what it declares is.
    [Test]
    [Arguments("from c in Customer select { v = sum(c.orders.each.|) }", "id,net,total")]
    [Arguments("from c in Customer select { v = max(c.orders.each.|) }", "code,id,net,tag,total")]
    [Arguments(
        "from c in Customer select { v = sum(c.orders.|) }",
        "each,each.id,each.net,each.total"
    )]
    [Arguments(
        "from o in Order group o by o.customer into g select { v = sum(g.each.|) }",
        "id,net,total"
    )]
    public async Task The_computed_members_that_the_function_takes_are_offered_after_each(
        string body,
        string expected
    )
    {
        const string Computed = """
            extension Order {
                net { this.total * 2 }
                tag { this.code + "!" }
                is_open { !this.paid }
            }

            """;

        var offered = Asked
            .Labels(Schema + Computed + $"query q() {{ {body} }}")
            .OrderBy(x => x, StringComparer.Ordinal);

        await Assert.That(string.Join(",", offered)).IsEqualTo(expected);
    }

    // What an aggregate takes of a collection begins with the collection.
    [Test]
    [Arguments("from c in Customer select { v = sum(|) }", "c.orders.each")]
    [Arguments("from o in Order group o by o.customer into g select { v = sum(|) }", "g.each")]
    [Arguments(
        "from c in Customer let paid = (from o in c.orders where o.paid select o) select { v = max(|) }",
        "c.orders.each,paid.each"
    )]
    [Arguments("from o in Order select { v = sum(|) }", "")]
    [Arguments("from c in Customer select { v = count(|) }", "")]
    public async Task A_collection_is_offered_with_its_each_at_the_start(
        string body,
        string expected
    )
    {
        var offered = Asked
            .Labels(Schema + $"query q() {{ {body} }}")
            .Where(x => x.EndsWith(".each", StringComparison.Ordinal))
            .OrderBy(x => x, StringComparer.Ordinal);

        await Assert.That(string.Join(",", offered)).IsEqualTo(expected);
    }

    [Test]
    public async Task A_let_that_names_rows_offers_each()
    {
        const string Body =
            "from c in Customer let paid = (from o in c.orders where o.paid select o) select { v = sum(paid.|) }";

        await Assert.That(Offered(Body)).IsEqualTo("each,each.id,each.total");
    }

    [Test]
    [Arguments("from c in Customer where c.orders.| select c")]
    [Arguments("from c in Customer select { v = sum(from o in c.orders.| select o.total) }")]
    [Arguments("from c in Customer select { v = sum(1 + c.orders.|) }")]
    [Arguments("from o in Order group o by o.customer into g select { g.| }")]
    [Arguments("from c in Customer select { v = sum(c.|) }")]
    public async Task Elsewhere_each_is_not_offered(string body)
    {
        await Assert.That(Offered(body)).DoesNotContain("each");
    }

    [Test]
    [Arguments("max(h.owner.each.names)")]
    [Arguments("max(h.owner.orders.each.code)")]
    public async Task A_let_has_the_type_of_the_member_named_each_and_of_the_short_form(
        string value
    )
    {
        const string Holders = """
            entity Holder {
                id: Int @primary
                owner: Owner
            }

            entity Owner {
                id: Int @primary
                each: Named
                orders: Set<Order>
            }

            entity Named {
                id: Int @primary
                names: Set<String>(from: Label, value: text)
            }

            entity Label {
                id: Int @primary
                named: Named
                text: String
            }

            """;

        var offered = Asked.Labels(
            Schema
                + Holders
                + $"query q() {{ from h in Holder let v = {value} where trim(|) select h }}"
        );

        await Assert.That(offered).Contains("v");
    }

    private static string Offered(string body) =>
        string.Join(
            ",",
            Asked.Labels(Schema + $"query q() {{ {body} }}").OrderBy(x => x, StringComparer.Ordinal)
        );
}
