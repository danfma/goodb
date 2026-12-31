namespace Goodb.SourceGeneration.Completions;

/// <summary>Completions for <c>group … by … into g</c> and queries over a group (087).</summary>
public sealed class CompletionGroupByTests
{
    private const string Schema = """
        module shop

        entity Shop {
            id: Int @primary
            name: String
        }

        entity Customer {
            id: Int @primary
            name: String
        }

        entity Currency {
            code: String @primary
            rate: Decimal
        }

        entity Order {
            id: Int @primary
            shop: Shop
            customer: Customer
            currency: Currency
            status: String
            total: Decimal
            paid: Bool
        }

        """;

    [Test]
    public async Task Dot_after_group_alias_offers_only_group_keys_not_row_members()
    {
        var items = Asked
            .At(
                Schema
                    + "query q() { from o in Order group o by shop = o.shop, o.status into g "
                    + "select { g.| } }"
            )
            .Items;

        var labels = items.Select(x => x.Label).ToList();

        await Assert.That(labels).IsEquivalentTo(["shop", "status"]);

        await Assert.That(items.First(x => x.Label == "shop").Detail).IsEqualTo("Shop");

        await Assert.That(items.First(x => x.Label == "status").Detail).IsEqualTo("String");

        var keyParts = Asked.Labels(
            Schema
                + "query q() { from o in Order group o by shop = o.shop, o.status into g "
                + "select { g.shop.| } }"
        );

        await Assert.That(keyParts).IsEquivalentTo(["id"]);
    }

    [Test]
    public async Task From_over_grouped_entity_alias_offers_entity_members()
    {
        var labels = Asked.Labels(
            Schema
                + "query q() { from o in Order group o by o.shop into g "
                + "select { g.shop; total = sum(from x in g select x.|) } }"
        );

        await Assert
            .That(labels)
            .Contains("total")
            .And.Contains("status")
            .And.Contains("shop")
            .And.Contains("customer");
    }

    [Test]
    public async Task From_over_grouped_shape_offers_only_kept_members()
    {
        var items = Asked
            .At(
                Schema
                    + "query q() { from o in Order join c in Currency on c.code == o.currency.code "
                    + "let net = o.total * c.rate; "
                    + "group { o.total; c.rate; net } by o.shop into g "
                    + "select { g.shop; s = sum(from x in g select x.|) } }"
            )
            .Items;

        var labels = items.Select(x => x.Label).ToList();

        await Assert.That(labels).IsEquivalentTo(["net", "rate", "total"]);
        await Assert.That(items.First(x => x.Label == "total").Detail).IsEqualTo("Decimal");
        await Assert.That(items.First(x => x.Label == "rate").Detail).IsEqualTo("Decimal");
        await Assert.That(items.First(x => x.Label == "net").Detail).IsEqualTo("Decimal");
    }

    [Test]
    public async Task Count_and_any_offer_group_alias_while_sum_and_all_do_not()
    {
        const string Prefix = Schema + "query q() { from o in Order group o by o.shop into g ";

        var inCount = Asked.Labels(Prefix + "select { n = count(|) } }");
        var inAny = Asked.Labels(Prefix + "where any(|) select { g.shop } }");
        var inSum = Asked.Labels(Prefix + "select { s = sum(|) } }");
        var inAll = Asked.Labels(Prefix + "select { a = all(|) } }");

        await Assert.That(inCount).Contains("g").And.Contains("from");
        await Assert.That(inAny).Contains("g").And.Contains("from");
        await Assert.That(inSum).Contains("from").And.DoesNotContain("g");
        await Assert.That(inAll).Contains("from").And.DoesNotContain("g");
    }

    [Test]
    public async Task From_in_inside_aggregate_offers_group_alias_while_plain_subquery_does_not()
    {
        const string Prefix = Schema + "query q() { from o in Order group o by o.shop into g ";

        var inAggregate = Asked.Labels(Prefix + "select { s = sum(from x in |) } }");
        var inPlainSubquery = Asked.Labels(Prefix + "select { xs = (from x in |) } }");

        await Assert.That(inAggregate).Contains("g").And.Contains("Order");
        await Assert.That(inPlainSubquery).Contains("Order").And.DoesNotContain("g");
    }

    [Test]
    public async Task Group_clause_keywords_and_post_group_clauses_are_offered_accurately()
    {
        var beforeGroup = Asked.Labels(Schema + "query q() { from o in Order | select o }");
        var afterRows = Asked.Labels(Schema + "query q() { from o in Order group o | }");
        var afterKeys = Asked.Labels(Schema + "query q() { from o in Order group o by o.shop | }");

        var afterGroup = Asked.Labels(
            Schema + "query q() { from o in Order group o by o.shop into g | select { g.shop } }"
        );

        var insideGroupQuery = Asked.Labels(
            Schema
                + "query q() { from o in Order group o by o.shop into g "
                + "select { n = count(from x in g |) } }"
        );

        await Assert.That(beforeGroup).Contains("group");
        await Assert.That(afterRows).Contains("by");
        await Assert.That(afterKeys).Contains("into");

        await Assert
            .That(afterGroup)
            .Contains("where")
            .And.Contains("let")
            .And.Contains("order by")
            .And.Contains("skip")
            .And.Contains("take")
            .And.Contains("select")
            .And.DoesNotContain("group")
            .And.DoesNotContain("join")
            .And.DoesNotContain("left join")
            .And.DoesNotContain("for update");

        await Assert.That(insideGroupQuery).IsEquivalentTo(["select", "where"]);
    }

    [Test]
    public async Task Post_group_let_over_group_aggregate_infers_result_type()
    {
        var labels = Asked.Labels(
            Schema
                + "query q() { from o in Order group o by o.shop into g "
                + "let last_status = max(from x in g select x.status); "
                + "where last_status.| select { g.shop } }"
        );

        await Assert.That(labels).Contains("StartsWith").And.Contains("Length");
    }

    [Test]
    public async Task Group_clause_position_and_post_group_where_scope_completions_are_accurate()
    {
        var afterOrder = Asked.Labels(
            Schema + "query q() { from o in Order order by o.id | select o }"
        );

        var afterGroupKeyword = Asked.Labels(Schema + "query q() { from o in Order group | }");

        var postGroupWhere = Asked.Labels(
            Schema
                + "query q() { from o in Order let doubled = o.total * 2; group o by o.status into g "
                + "where | select { g.status } }"
        );

        await Assert.That(afterOrder).DoesNotContain("group");
        await Assert.That(afterGroupKeyword).Contains("o");

        await Assert
            .That(postGroupWhere)
            .Contains("g.status")
            .And.DoesNotContain("g")
            .And.Contains("count")
            .And.Contains("sum")
            .And.DoesNotContain("o")
            .And.DoesNotContain("doubled");
    }

    [Test]
    public async Task Nullable_kept_shape_member_and_composite_group_key_parts_show_expected_completions()
    {
        const string ExtendedSchema =
            Schema
            + """
                entity Region {
                    country: String
                    code: String
                    label: String

                    rules {
                        primary(country, code)
                    }
                }

                entity Store {
                    id: Int @primary
                    region: Region?
                }

                entity Bonus {
                    id: Int @primary
                    order: Order
                    rate: Decimal
                }

                """;

        var shapeItems = Asked
            .At(
                ExtendedSchema
                    + "query q() { from o in Order left join b in Bonus on b.order.id == o.id "
                    + "group { o.total; bonus = b?.rate } by o.status into g "
                    + "select { g.status; s = sum(from x in g select x.|) } }"
            )
            .Items;

        var byLabel = shapeItems.ToDictionary(x => x.Label, x => x.Detail);

        await Assert.That(byLabel["total"]).IsEqualTo("Decimal");
        await Assert.That(byLabel["bonus"]).IsEqualTo("Decimal?");

        var compositeParts = Asked.Labels(
            ExtendedSchema
                + "query q() { from s in Store group s by s.region into g select { k = g.region.| } }"
        );

        await Assert
            .That(compositeParts)
            .Contains("country")
            .And.Contains("code")
            .And.DoesNotContain("label");
    }

    [Test]
    public async Task Alternate_key_group_reference_offers_alternate_key_parts_and_group_shape_hides_parts()
    {
        const string AlternateSchema = """
            module hotel

            entity Room {
                id: Int @primary
                tenant_id: Int
                code: String
                name: String

                rules {
                    unique(tenant_id, code)
                }
            }

            entity Booking {
                id: Int @primary
                tenant_id: Int
                room: Room by (tenant_id shared, code)
            }

            """;

        var groupKeys = Asked
            .At(
                AlternateSchema
                    + "query q() { from b in Booking group b by b.room into g select { k = g.| } }"
            )
            .Items;

        await Assert.That(groupKeys.First(x => x.Label == "room").Detail).IsEqualTo("Room");

        var alternateParts = Asked.Labels(
            AlternateSchema
                + "query q() { from b in Booking group b by b.room into g select { k = g.room.| } }"
        );

        await Assert
            .That(alternateParts)
            .Contains("tenant_id")
            .And.Contains("code")
            .And.DoesNotContain("id")
            .And.DoesNotContain("name");

        var shapeSubMembers = Asked.Labels(
            AlternateSchema
                + "query q() { from b in Booking group { b.room } by b.tenant_id into g "
                + "select { g.tenant_id; n = count(from x in g select x.room.|) } }"
        );

        await Assert.That(shapeSubMembers).IsEmpty();
    }

    [Test]
    public async Task Nested_alternate_key_group_reference_offers_only_referenced_parts()
    {
        const string NestedAlternateSchema = """
            module nested_alt

            entity Org {
                tenant_id: Int
                code: String

                rules {
                    primary(tenant_id, code)
                }
            }

            entity PartialSlot {
                id: Int @primary
                org: Org
                code: String

                rules {
                    unique(org.tenant_id, code)
                }
            }

            entity WholeSlot {
                id: Int @primary
                org: Org @unique
            }

            entity Entry {
                id: Int @primary
                partial: PartialSlot by (org.tenant_id, code)
                whole: WholeSlot by (org)
            }

            """;

        var partialTop = Asked.Labels(
            NestedAlternateSchema
                + "query q() { from e in Entry group e by e.partial into g select { k = g.partial.| } }"
        );

        await Assert.That(partialTop).Contains("org").And.Contains("code").And.DoesNotContain("id");

        var partialNested = Asked.Labels(
            NestedAlternateSchema
                + "query q() { from e in Entry group e by e.partial into g select { k = g.partial.org.| } }"
        );

        await Assert.That(partialNested).Contains("tenant_id").And.DoesNotContain("code");

        var wholeTop = Asked.Labels(
            NestedAlternateSchema
                + "query q() { from e in Entry group e by e.whole into g select { k = g.whole.| } }"
        );

        await Assert.That(wholeTop).Contains("org").And.DoesNotContain("id");

        var wholeNested = Asked.Labels(
            NestedAlternateSchema
                + "query q() { from e in Entry group e by e.whole into g select { k = g.whole.org.| } }"
        );

        await Assert.That(wholeNested).Contains("tenant_id").And.Contains("code");
    }

    [Test]
    public async Task Self_referencing_duplicate_let_in_group_key_completes_without_stack_overflow()
    {
        var labels = Asked.Labels(
            Schema
                + "query q() { from o in Order let a = 1; let a = a + 1; "
                + "group o by x = a into g select { g.| } }"
        );

        await Assert.That(labels).Contains("x");
    }
}
