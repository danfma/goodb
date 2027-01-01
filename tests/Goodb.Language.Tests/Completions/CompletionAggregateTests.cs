namespace Goodb.SourceGeneration.Completions;

/// <summary>Completions for aggregate functions and what goes inside their parentheses (087).</summary>
public sealed class CompletionAggregateTests
{
    private const string Schema = """
        module shop

        entity Customer {
            id: Int @primary
            name: String
            orders: Set<Order>
            tags: Set<String>
            notes: Set<String>(from: Note, value: text)
            labels: Set<String>(table: "customer_labels")
        }

        entity Order {
            id: Int @primary
            customer: Customer
            code: String
            total: Decimal
            paid: Bool
        }

        entity Note {
            id: Int @primary
            customer: Customer
            text: String
        }

        """;

    private static readonly string[] Aggregates =
    [
        "count",
        "any",
        "all",
        "sum",
        "average",
        "min",
        "max",
    ];

    [Test]
    [Arguments("from c in Customer where | select c")]
    [Arguments("from c in Customer let n = | select c")]
    [Arguments("from c in Customer select { n = | }")]
    [Arguments("select |")]
    public async Task Query_value_positions_offer_all_seven_aggregate_functions(string body)
    {
        var labels = Asked.Labels(Schema + $"query q() {{ {body} }}");

        foreach (var aggregate in Aggregates)
        {
            await Assert.That(labels).Contains(aggregate);
        }
    }

    // Their names are offered to a query alone: a value of a mutation, a check, a default and a policy are offered none.
    [Test]
    [Arguments("mutation m() { insert Order o { o.total = | } }")]
    [Arguments("mutation m() { update Order o matched by o.id == 1 { o.total = | } }")]
    [Arguments("entity E { id: Int @primary; n: Int @check(|) }")]
    [Arguments("entity E { id: Int @primary; n: Int; rules { check(|) } }")]
    [Arguments("entity E { id: Int @primary; made: DateTime @default(|) }")]
    [Arguments("entity E { id: Int @primary; n: Int; rules { postgres::policy(|) } }")]
    [Arguments("entity E { id: Int @primary; n: Int; rules { index(n, where: |) } }")]
    [Arguments("entity E { id: Int @primary; n: Int; rules { unique(n, where: |) } }")]
    public async Task No_aggregate_function_is_offered_outside_a_query(string written)
    {
        var labels = Asked.Labels(Schema + written);

        await Assert.That(labels).IsNotEmpty();

        foreach (var aggregate in Aggregates)
        {
            await Assert.That(labels).DoesNotContain(aggregate);
        }
    }

    // The 'where' of a write takes 'any(from …)' and 'all(from …)' alone (104).
    [Test]
    [Arguments("mutation m() { update Customer c where | set { c.name = \"a\" } }")]
    [Arguments("mutation m() { delete Customer c where | }")]
    [Arguments("mutation m() { delete Customer c where c.id == 1 && !| }")]
    public async Task The_where_of_a_write_offers_any_and_all(string written)
    {
        var labels = Asked.Labels(Schema + written);

        await Assert.That(labels.Intersect(Aggregates)).IsEquivalentTo(["any", "all"]);
    }

    // The 'set' of an update takes each of them, over a query alone (112).
    [Test]
    [Arguments("o.total = |")]
    [Arguments("o.total += |")]
    [Arguments("o.total ??= |")]
    [Arguments("o.total = 1 + |")]
    public async Task The_set_of_an_update_offers_all_seven(string assignment)
    {
        const string Prefix = Schema + "mutation m() { update Order o where o.id == 1 set { ";
        var labels = Asked.Labels($"{Prefix}{assignment} }} }}");

        await Assert.That(labels.Intersect(Aggregates)).IsEquivalentTo(Aggregates);

        await Assert.That(Asked.Labels($"{Prefix}o.total = sum(|) }} }}")).IsEquivalentTo(["from"]);
    }

    [Test]
    [Arguments("any")]
    [Arguments("all")]
    public async Task Inside_any_and_all_of_a_write_a_query_is_offered(string function)
    {
        const string Prefix = Schema + "mutation m(paid: Bool?) { delete Customer c where ";
        var source = Asked.Labels($"{Prefix}{function}(from o in | }}");
        var condition = Asked.Labels($"{Prefix}{function}(from o in c.orders where |) }}");
        var member = Asked.Labels($"{Prefix}{function}(from o in c.orders where o.|) }}");
        var after = Asked.Labels($"{Prefix}{function}(from o in c.orders where o.paid |) }}");

        await Assert.That(Asked.Labels($"{Prefix}{function}(|) }}")).IsEquivalentTo(["from"]);
        await Assert.That(source).Contains("Order").And.Contains("c.orders");
        await Assert.That(condition.Where(x => x == "c")).HasSingleItem();
        await Assert.That(condition).Contains("o").And.Contains("count");
        await Assert.That(member).Contains("paid").And.Contains("customer");
        await Assert
            .That(after)
            .Contains("select")
            .And.DoesNotContain("when")
            .And.DoesNotContain("or where");
    }

    [Test]
    public async Task Row_and_value_collections_no_longer_offer_removed_PascalCase_methods()
    {
        var ofOrders = Asked.Labels(
            Schema + "query q() { from c in Customer where c.orders.| select c }"
        );

        var ofTags = Asked.Labels(
            Schema + "query q() { from c in Customer where c.tags.| select c }"
        );

        await Assert
            .That(ofOrders)
            .DoesNotContain("Count")
            .And.DoesNotContain("Any")
            .And.DoesNotContain("Sum");

        await Assert
            .That(ofTags)
            .DoesNotContain("Contains")
            .And.DoesNotContain("Count")
            .And.DoesNotContain("Any");
    }

    [Test]
    public async Task Inside_count_and_any_offers_from_collections_and_let_collections()
    {
        const string Prefix =
            Schema
            + "query q() { from c in Customer let paid = (from o in c.orders where o.paid select o) ";

        var inCount = Asked.Labels(Prefix + "select { n = count(|) } }");
        var inAny = Asked.Labels(Prefix + "where any(|) select c }");

        await Assert
            .That(inCount)
            .Contains("from")
            .And.Contains("c.orders")
            .And.Contains("c.tags")
            .And.Contains("c.notes")
            .And.Contains("paid");

        await Assert
            .That(inAny)
            .Contains("from")
            .And.Contains("c.orders")
            .And.Contains("c.notes")
            .And.Contains("paid")
            .And.DoesNotContain("c.tags");
    }

    [Test]
    public async Task Inside_all_and_summary_aggregates_offers_what_they_accept()
    {
        const string Prefix =
            Schema
            + "query q() { from c in Customer "
            + "let paid = (from o in c.orders where o.paid select o) "
            + "let flags = (from o in c.orders select o.paid) "
            + "let totals = (from o in c.orders select o.total) ";

        var inAll = Asked.Labels(Prefix + "where all(|) select c }");
        var inSum = Asked.Labels(Prefix + "select { s = sum(|) } }");
        var inMax = Asked.Labels(Prefix + "select { m = max(|) } }");

        await Assert
            .That(inAll)
            .Contains("from")
            .And.Contains("flags")
            .And.DoesNotContain("paid")
            .And.DoesNotContain("totals")
            .And.DoesNotContain("c.orders")
            .And.DoesNotContain("c.notes")
            .And.DoesNotContain("c.tags");

        await Assert
            .That(inSum)
            .Contains("from")
            .And.Contains("totals")
            .And.DoesNotContain("paid")
            .And.DoesNotContain("flags")
            .And.DoesNotContain("c.orders")
            .And.DoesNotContain("c.notes")
            .And.DoesNotContain("c.tags");

        await Assert
            .That(inMax)
            .Contains("from")
            .And.Contains("c.notes")
            .And.Contains("totals")
            .And.DoesNotContain("paid")
            .And.DoesNotContain("flags")
            .And.DoesNotContain("c.orders")
            .And.DoesNotContain("c.tags");
    }

    [Test]
    public async Task Inside_from_of_an_aggregate_offers_entities_collections_and_let_collections()
    {
        var labels = Asked.Labels(
            Schema
                + "query q() { from c in Customer let paid = (from o in c.orders where o.paid select o); "
                + "select { n = count(from x in |) } }"
        );

        await Assert
            .That(labels)
            .Contains("Order")
            .And.Contains("c.orders")
            .And.Contains("c.notes")
            .And.Contains("paid");
    }

    [Test]
    public async Task Inside_count_in_a_mutation_offers_only_column_value_collections()
    {
        var labels = Asked.Labels(Schema + "mutation m() { delete Customer c where count(|) > 0 }");

        await Assert
            .That(labels)
            .Contains("c.tags")
            .And.DoesNotContain("from")
            .And.DoesNotContain("c.orders");
    }

    [Test]
    public async Task Summary_over_inline_subquery_infers_result_type_for_member_completions()
    {
        var throughLet = Asked.Labels(
            Schema
                + "query q() { from c in Customer let m = max(from o in c.orders select o.code); where trim(|) select c }"
        );

        var ofNumber = Asked.Labels(
            Schema
                + "query q() { from c in Customer let m = sum(from o in c.orders select o.total); where trim(|) select c }"
        );

        await Assert.That(throughLet).Contains("m");
        await Assert.That(ofNumber).DoesNotContain("m");
    }

    [Test]
    public async Task Self_referencing_let_does_not_overflow_stack_during_completion()
    {
        var inSum = Asked.Labels(
            Schema
                + "query q() { from c in Customer let a = (from o in c.orders select a); select { s = sum(|) } }"
        );

        var onLet = Asked.Labels(
            Schema
                + "query q() { from c in Customer let a = (from o in c.orders select a); where a.| select c }"
        );

        await Assert.That(inSum).Contains("from");
        await Assert.That(onLet).IsEmpty();
    }

    [Test]
    public async Task Incomplete_function_without_result_type_does_not_throw_during_aggregate_completion()
    {
        var labels = Asked.Labels(
            Schema
                + "function broken(): ; "
                + "query q() { from c in Customer let f = (from o in c.orders select broken()); select { s = sum(|) } }"
        );

        await Assert.That(labels).Contains("from").And.DoesNotContain("f");
    }

    [Test]
    public async Task Let_bound_scalar_table_collection_is_not_offered_to_summary_or_all_aggregates()
    {
        const string Prefix =
            Schema
            + "query q() { from c in Customer "
            + "let raw_labels = c.labels "
            + "let selected_labels = (from x in c.labels select x) ";

        var inCount = Asked.Labels(Prefix + "select { n = count(|) } }");
        var inMax = Asked.Labels(Prefix + "select { m = max(|) } }");

        await Assert.That(inCount).Contains("raw_labels").And.Contains("selected_labels");
        await Assert.That(inMax).DoesNotContain("raw_labels").And.Contains("selected_labels");
    }

    [Test]
    public async Task Nested_select_offers_aggregate_functions_and_invalid_table_aggregate_has_no_members()
    {
        var nestedSelect = Asked.Labels(
            Schema
                + "query q() { from c in Customer select { s = sum(from o in c.orders select |) } }"
        );

        var bareTableMin = Asked.Labels(
            Schema + "query q() { from c in Customer where min(c.labels).| select c }"
        );

        await Assert.That(nestedSelect).Contains("count").And.Contains("sum");
        await Assert.That(bareTableMin).IsEmpty();
    }

    [Test]
    public async Task Cross_module_inline_subquery_preserves_module_qualifier_for_aggregate_type_inference()
    {
        const string Billing = """
            module billing

            entity Invoice {
                id: Int @primary
                number: String
            }
            """;

        const string Local = """
            module shop

            entity Invoice {
                id: Int @primary
                amount: Decimal
            }

            query q() {
                from i in Invoice
                let m = max(from b in billing.Invoice select b.number)
                where trim(|)
                select i
            }
            """;

        var labels = Asked.Labels(Local, Billing);

        await Assert.That(labels).Contains("m");
    }
}
