using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 087 (Part 2, #30): <c>group &lt;rows&gt; by &lt;key&gt;, … into &lt;name&gt;</c> and aggregates over the group.</summary>
public sealed class GroupByTests
{
    private const string Schema = """
        module shop

        session tenant_id: Int

        entity Shop {
          id: Int @primary
          name: String
        }

        entity Customer {
          id: Int @primary
          name: String
          rate: Decimal
          orders: Set<Order>
        }

        entity Order {
          id: Int @primary
          tenant: Int
          shop: Shop
          customer: Customer
          placed_at: DateTime
          total: Decimal
          tax: Decimal
          status: String
          paid: Bool
          note: String?
          payload: Json?
          raw: JsonText?
          tags: Set<String>

          rules {
            postgres::policy(tenant == session.tenant_id)
          }
        }

        entity Delivery {
          id: Int @primary
          order_id: Int
          carrier: String?
        }
        """;

    [Test]
    public async Task Headline_grouped_query_generates_single_statement_with_group_by_having_and_filters()
    {
        const string Unit = """
            query sales_by_shop(since: DateTime) {
              from o in Order
              where o.placed_at >= since
              group o by shop = o.shop into g
              let revenue = sum(from o in g select o.total)
              where count(g) > 10
              order by revenue descending
              select {
                g.shop
                revenue
                orders = count(g)
                paid = count(from o in g where o.status == "paid")
                buyers = count(from o in g where o.status == "paid" select distinct o.customer)
              }
            }
            """;

        var diagnostics = Filled.Diagnostics(Schema, Unit);
        var generated = Filled.Generated(Schema, Unit);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("GROUP BY");
        await Assert.That(generated).Contains("HAVING");
        await Assert.That(generated).Contains("FILTER (WHERE");
        await Assert.That(generated).Contains("count(DISTINCT");
        await Assert.That(generated).DoesNotContain("CROSS JOIN LATERAL");
    }

    [Test]
    public async Task Path_keys_reference_keys_and_computed_keys_compile_for_both_dialects()
    {
        const string Units = """
            query by_paths() {
              from o in Order
              group o by o.shop, o.status into g
              order by g.shop, g.status
              select {
                g.shop
                g.status
                n = count(g)
                any_paid = any(from x in g where x.paid)
                all_paid = all(from x in g select x.paid)
                total = sum(from x in g select x.total)
                mean = average(from x in g select x.total)
                smallest = min(from x in g select x.total)
                largest = max(from x in g select x.total)
              }
            }

            query by_shop_name() {
              from o in Order
              group o by shop_name = o.shop.name into g
              select { g.shop_name; n = count(g) }
            }

            query by_decimal_and_computed(offset: Decimal) {
              from o in Order
              group o by price = o.total, shifted = o.total - offset into g
              order by g.price
              select { g.price; g.shifted; n = count(g) }
            }
            """;

        var diagnostics = Filled.Diagnostics(Schema, Units);
        var generated = Filled.Generated(Schema, Units);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("COLLATE goodb_decimal");
        await Assert.That(generated).Contains("goodb_decimal_sum");
        await Assert.That(generated).Contains("goodb_decimal_avg");
        await Assert.That(generated).Contains("goodb_decimal_min");
        await Assert.That(generated).Contains("goodb_decimal_max");
    }

    [Test]
    public async Task Group_shape_with_join_left_join_and_pre_group_let_compiles()
    {
        const string Units = """
            query joined_shape() {
              from o in Order
              join c in Customer on c.id == o.customer.id
              let net = o.total - o.tax
              group { o.total; c.rate; net } by o.shop into g
              select {
                g.shop
                gross = sum(from x in g select x.total)
                weighted = sum(from x in g select x.net * x.rate)
              }
            }

            query left_joined_shape() {
              from o in Order
              left join d in Delivery on d.order_id == o.id
              group { o.id; delivery_id = d?.id; carrier = d?.carrier } by o.shop into g
              select {
                g.shop
                orders = count(g)
                delivered = count(from x in g where x.delivery_id is not null)
                carriers = count(from x in g where x.delivery_id is not null select distinct x.carrier)
              }
            }
            """;

        var diagnostics = Filled.Diagnostics(Schema, Units);

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Grouped_query_works_in_parentheses_stream_query_into_and_optional_when()
    {
        const string Units = """
            stream query streamed_groups(status: String? = null, min_orders: Int? = null) {
              from o in Order
              where o.status == status when status
              group o by o.shop into g
              where count(g) >= min_orders when min_orders
              order by g.shop
              select { g.shop; orders = count(g) } into MyApp.ShopRow
            }

            query group_count() {
              select count(from o in Order group o by o.shop into g)
            }

            query has_large_shop() {
              select any(from o in Order group o by o.shop into g where count(g) > 5)
            }

            query customer_status_breakdown() {
              from c in Customer
              select {
                c.id
                by_status = (
                  from o in c.orders
                  group o by o.status into g
                  order by g.status
                  select { g.status; n = count(g); total = sum(from x in g select x.total) }
                )
              }
            }
            """;

        var diagnostics = Filled.Diagnostics(Schema, Units);

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Group_and_by_remain_unreserved_names()
    {
        const string NonReservedSchema = """
            module naming

            entity Group {
              id: Int @primary
              by: Int
            }

            entity Item {
              id: Int @primary
              group: String
              by: Int
            }
            """;

        const string Units = """
            query group(p_group: String, p_by: Int) {
              from by in Item
              let group_val = by.group
              where by.group == p_group && by.by >= p_by
              group by by by.group, by = by.by into g
              order by g.group, g.by
              select { g.group; g.by; n = count(g) }
            }

            query by(group: String, by: Int) {
              from row in Item
              where row.group == group && row.by == by
              group row by row.group, row.by into group_rows
              select { group_rows.group; group_rows.by; n = count(group_rows) }
            }

            query read_group_entity(by: Int) {
              from g_row in Group
              where g_row.by == by
              group g_row by g_row.by into g
              select { g.by; n = count(g) }
            }
            """;

        var diagnostics = Filled.Diagnostics(NonReservedSchema, Units);

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("from o in Order group o by o.shop select { o.shop }", "ORM615")]
    [Arguments("from o in Order group o into g select { n = count(g) }", "ORM615")]
    [Arguments("from o in Order group o by into g select { n = count(g) }", "ORM615")]
    [Arguments("from o in Order group o by o.shop into select { n = count(g) }", "ORM615")]
    [Arguments(
        "from o in Order group o by o.shop into g group o by o.status into g2 select { g2.status }",
        "ORM615"
    )]
    [Arguments("from o in Order group o by o.shop, o.shop into g select { g.shop }", "ORM615")]
    [Arguments("from o in Order group o by o.total + 1 into g select { n = count(g) }", "ORM615")]
    [Arguments(
        "from o in Order order by o.id group o by o.shop into g select { g.shop }",
        "ORM615"
    )]
    [Arguments(
        "from o in Order group o by o.shop into g join c in Customer on c.id == g.shop select { g.shop }",
        "ORM615"
    )]
    [Arguments("from o in Order group { } by o.shop into g select { g.shop }", "ORM615")]
    [Arguments(
        "from o in Order join c in Customer on c.id == o.customer.id group { o.id; c.id } by o.shop into g select { g.shop }",
        "ORM615"
    )]
    public async Task Invalid_group_clause_reports_ORM615(string body, string expectedId)
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {body} }}");

        await Assert
            .That(diagnostics.Any(x => x.StartsWith(expectedId, System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task Group_in_rowless_query_or_mutation_reports_ORM615()
    {
        var rowless = Filled.Diagnostics(
            Schema,
            "query q() { group o by o.shop into g select { n = 1 } }"
        );

        var mutation = Filled.Diagnostics(
            Schema,
            "mutation m() { update Order o where o.id == 1 group o by o.shop into g set { o.paid = true } }"
        );

        await Assert
            .That(rowless.Any(x => x.StartsWith("ORM615", System.StringComparison.Ordinal)))
            .IsTrue();

        await Assert
            .That(mutation.Any(x => x.StartsWith("ORM615", System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    [Arguments("from o in Order group o by o.payload into g select { n = count(g) }", "ORM616")]
    [Arguments("from o in Order group o by o.raw into g select { n = count(g) }", "ORM616")]
    [Arguments("from o in Order group o by o.tags into g select { n = count(g) }", "ORM616")]
    [Arguments("from o in Order group o by k = o into g select { n = count(g) }", "ORM616")]
    [Arguments("from o in Order group unknown by o.shop into g select { g.shop }", "ORM616")]
    [Arguments("from o in Order group { o.tags } by o.shop into g select { g.shop }", "ORM616")]
    [Arguments("from o in Order group o by o.shop into g select { name = g.shop.name }", "ORM616")]
    public async Task Invalid_group_key_or_rows_reports_ORM616(string body, string expectedId)
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {body} }}");

        await Assert
            .That(diagnostics.Any(x => x.StartsWith(expectedId, System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    [Arguments("from o in Order group o by o.shop into g select { o.total }", "ORM617")]
    [Arguments(
        "from o in Order let x = o.total; group o by o.shop into g select { g.shop; x }",
        "ORM617"
    )]
    [Arguments("from o in Order group o by o.shop into g where o.paid select { g.shop }", "ORM617")]
    [Arguments("from o in Order group o by o.shop into g select g", "ORM617")]
    [Arguments("from o in Order group o by o.shop into g select o", "ORM617")]
    [Arguments("from o in Order group o by o.shop into g select o { id }", "ORM617")]
    [Arguments("from o in Order group o by o.shop into g select { g }", "ORM617")]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; rows = (from x in g select x) }",
        "ORM617"
    )]
    [Arguments("from c in Customer group c by c.name into g select { g.name; c.orders }", "ORM617")]
    [Arguments(
        "from o in Order group o by o.shop into g let rows = (from x in g select x); select { g.shop; n = count(rows) }",
        "ORM617"
    )]
    public async Task Invalid_group_scope_use_reports_ORM617(string body, string expectedId)
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {body} }}");

        await Assert
            .That(diagnostics.Any(x => x.StartsWith(expectedId, System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; n = count(from x in g join c in Customer on c.id == x.customer.id) }",
        "ORM618"
    )]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; n = sum(from x in g let t = x.total; select t) }",
        "ORM618"
    )]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; n = count(from x in g order by x.id) }",
        "ORM618"
    )]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; n = count(from x in g skip 1) }",
        "ORM618"
    )]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; n = count(from x in g take 1) }",
        "ORM618"
    )]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; n = count(from x in g group x by x.status into g2) }",
        "ORM618"
    )]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; n = sum(from x in g select distinct x.total) }",
        "ORM618"
    )]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; n = count(from x in g where any(from d in Delivery where d.order_id == x.id)) }",
        "ORM618"
    )]
    public async Task Unsupported_clause_inside_query_over_group_reports_ORM618(
        string body,
        string expectedId
    )
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {body} }}");

        await Assert
            .That(diagnostics.Any(x => x.StartsWith(expectedId, System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    [Arguments("from o in Order select { n = count(o) }", "ORM619")]
    [Arguments("from o in Order select { n = sum(from x in o select x.total) }", "ORM619")]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; s = sum(g.total) }",
        "ORM619"
    )]
    public async Task Row_aggregate_without_group_or_member_shorthand_reports_ORM619(
        string body,
        string expectedId
    )
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {body} }}");

        await Assert
            .That(diagnostics.Any(x => x.StartsWith(expectedId, System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    [Arguments("o")]
    [Arguments("{ o.total }")]
    public async Task A_grouped_row_alone_in_a_list_is_a_row_whatever_was_grouped(string rows)
    {
        var body =
            $"from o in Order group {rows} by o.shop into g select {{ n = count(from x in g where x.total in x) }}";

        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {body} }}").ToList();

        await Assert.That(diagnostics.Count).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM065");
        await Assert.That(diagnostics[0]).Contains("'x' is a row; compare one of its members");
    }

    [Test]
    public async Task Group_with_row_lock_reports_ORM491()
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            """
            query q() {
              from o in Order
              group o by o.shop into g
              order by g.shop
              lock o to delete
              select { g.shop; n = count(g) }
            }
            """
        );

        await Assert
            .That(diagnostics.Any(x => x.StartsWith("ORM491", System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task Shadowing_group_alias_or_outer_alias_reports_ORM064()
    {
        var shadowGroup = Filled.Diagnostics(
            Schema,
            """
            query q() {
              from o in Order
              group o by o.shop into g
              select { g.shop; n = count(from g in g) }
            }
            """
        );

        var shadowOuter = Filled.Diagnostics(
            Schema,
            """
            query q() {
              from c in Customer
              select {
                c.id
                by_status = (
                  from o in c.orders
                  group o by o.status into g
                  select { g.status; n = count(from c in g) }
                )
              }
            }
            """
        );

        await Assert
            .That(shadowGroup.Any(x => x.StartsWith("ORM064", System.StringComparison.Ordinal)))
            .IsTrue();

        await Assert
            .That(shadowOuter.Any(x => x.StartsWith("ORM064", System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task When_inside_group_aggregate_in_rowless_query_leaves_its_filter_out()
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            """
            query q(status: String? = null) {
              select {
                shops = (
                  from o in Order
                  group o by o.shop into g
                  select {
                    g.shop
                    paid = count(from x in g where x.status == status when status)
                  }
                )
              }
            }
            """
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Computed_group_key_navigating_to_one_reference_emits_join_before_lateral()
    {
        const string Unit = """
            query q() {
              from o in Order
              group o by shop_upper = upper(o.shop.name) into g
              order by g.shop_upper
              select { g.shop_upper; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var generated = Filled.Generated(Schema, Unit);

        var joinIndex = generated.IndexOf("INNER JOIN", System.StringComparison.Ordinal);
        var lateralIndex = generated.IndexOf("CROSS JOIN LATERAL", System.StringComparison.Ordinal);

        await Assert.That(joinIndex).IsGreaterThan(-1);
        await Assert.That(lateralIndex).IsGreaterThan(joinIndex);
    }

    [Test]
    public async Task Grouped_query_with_nested_collection_member_seals_group_before_lateral()
    {
        const string Unit = """
            query q() {
              from o in Order
              group o by shop = o.shop into g
              order by g.shop
              take 2
              select {
                g.shop
                n = count(g)
                shops = (from sh in Shop where sh.id == g.shop.id select { sh.name })
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var generated = Filled.Generated(Schema, Unit);

        var groupByIndex = generated.IndexOf("GROUP BY", System.StringComparison.Ordinal);
        var limitIndex = generated.IndexOf("LIMIT 2", System.StringComparison.Ordinal);
        var lateralIndex = generated.IndexOf("CROSS JOIN LATERAL", System.StringComparison.Ordinal);

        await Assert.That(groupByIndex).IsGreaterThan(-1);
        await Assert.That(limitIndex).IsGreaterThan(groupByIndex);
        await Assert.That(lateralIndex).IsGreaterThan(limitIndex);
    }

    [Test]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; n = count(from x in g select { x.does_not_exist }) }",
        "ORM011"
    )]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; ok = any(from x in g select x { does_not_exist }) }",
        "ORM011"
    )]
    [Arguments("from o in Order group o by o.shop into __g select { __g.shop }", "ORM117")]
    [Arguments(
        "from o in Order group o by o.shop into g select { g.shop; n = count(o) }",
        "ORM617"
    )]
    [Arguments(
        "from c in Customer group c by c.name into g select { g.name; n = count(c.orders) }",
        "ORM617"
    )]
    public async Task Group_edge_case_diagnostics_are_reported(string body, string expectedId)
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {body} }}");

        await Assert
            .That(diagnostics.Any(x => x.StartsWith(expectedId, System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task All_over_grouped_and_paged_subquery_compiles_cleanly()
    {
        const string Unit = """
            query q() {
              select all(
                from o in Order
                group o by o.shop into g
                order by count(g) descending
                take 2
                select count(g) > 1
              )
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var generated = Filled.Generated(Schema, Unit);

        await Assert.That(generated).Contains("GROUP BY");
        await Assert.That(generated).Contains("LIMIT 2");
        await Assert.That(generated).Contains("IS NOT TRUE");
    }

    [Test]
    [Arguments("mutation m() { delete Order o where o.id == 1 group o by o.shop into g }")]
    [Arguments(
        "mutation m() { with x = (delete Order o where o.id == 1 group o by o.shop into g); delete Order d where d.id == 2 }"
    )]
    public async Task Group_in_delete_or_with_command_reports_ORM615(string mutation)
    {
        var diagnostics = Filled.Diagnostics(Schema, mutation);

        await Assert
            .That(diagnostics.Any(x => x.StartsWith("ORM615", System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task Unused_post_group_let_does_not_leak_navigation_joins()
    {
        const string Unit = """
            query q() {
              from o in Order
              group o by o.shop into g
              let unused = count(from x in g where x.shop.name == "north")
              select { g.shop; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();

        var generated = Filled.Generated(Schema, Unit);

        await Assert.That(generated).DoesNotContain("JOIN");
    }

    [Test]
    [Arguments(
        "from o in Order group o by o.shop into g let avg_total = average(from x in g select x.total); select { g.shop; hi = count(from x in g where x.total > avg_total) }"
    )]
    [Arguments(
        "from o in Order group o by o.shop into g let avg_total = average(from x in g select x.total); select { g.shop; diff = sum(from x in g select x.total - avg_total) }"
    )]
    [Arguments(
        "from o in Order group o by o.shop into g let avg_total = average(from x in g select x.total); select { g.shop; ok = all(from x in g select x.total >= avg_total) }"
    )]
    [Arguments(
        "from o in Order group o by o.shop into g let n = count(g); select { g.shop; d = count(from x in g select distinct n) }"
    )]
    public async Task Post_group_let_aggregate_referenced_inside_group_query_reports_ORM618(
        string body
    )
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {body} }}");

        await Assert
            .That(diagnostics.Any(x => x.StartsWith("ORM618", System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task Grouped_query_with_collection_reading_post_group_aggregate_exports_aggregate()
    {
        const string Unit = """
            query q() {
              from o in Order
              group o by shop = o.shop into g
              let max_total = max(from x in g select x.total)
              order by g.shop
              select {
                g.shop
                max_total
                top_orders = (
                  from o2 in Order
                  where o2.shop == g.shop && o2.total == max_total && count(g) > 0
                  order by o2.id
                  select { o2.id }
                )
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var generated = Filled.Generated(Schema, Unit);

        await Assert.That(generated).Contains("__ga");
        await Assert.That(generated).Contains("GROUP BY");
    }

    [Test]
    [Arguments(
        "from o in Order group { bad = o.total + count(from d in Delivery where d.order_id == o.id) } by o.shop into g select { g.shop; n = count(g) }"
    )]
    [Arguments(
        "from o in Order group o by k = count(from d in Delivery where d.order_id == o.id) + 1 into g select { g.k; n = count(g) }"
    )]
    public async Task Nested_aggregate_inside_group_rows_or_key_expression_reports_ORM616(
        string body
    )
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {body} }}");

        await Assert
            .That(diagnostics.Any(x => x.StartsWith("ORM616", System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task Pre_group_single_use_let_subquery_in_group_shape_is_hoisted_before_group_by()
    {
        const string Unit = """
            query q() {
              from o in Order
              let dcnt = count(from d in Delivery where d.order_id == o.id)
              group { dcnt } by shop = o.shop into g
              order by g.shop
              select {
                g.shop
                deliveries = sum(from x in g select x.dcnt)
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var generated = Filled.Generated(Schema, Unit);

        await Assert.That(generated).Contains("GROUP BY");
        await Assert.That(generated).DoesNotContain("sum((SELECT");
    }

    [Test]
    public async Task Computed_group_key_without_collection_members_does_not_wrap_derived_table()
    {
        const string Unit = """
            query q(offset: Decimal) {
              from o in Order
              group o by shifted = o.total - offset into g
              order by g.shifted
              select { g.shifted; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var generated = Filled.Generated(Schema, Unit);

        await Assert.That(generated).DoesNotContain("__gs0");
    }

    [Test]
    public async Task Bare_select_of_post_group_let_reports_neutral_ORM617_message()
    {
        const string Unit = """
            query q() {
              from o in Order
              group o by o.shop into g
              let revenue = sum(from x in g select x.total)
              select revenue
            }
            """;

        var diagnostics = Filled.Diagnostics(Schema, Unit);

        await Assert
            .That(diagnostics.Any(x => x.StartsWith("ORM617", System.StringComparison.Ordinal)))
            .IsTrue();

        await Assert.That(diagnostics.Any(x => x.Contains("was before 'group'"))).IsFalse();
    }

    [Test]
    public async Task Exponential_post_group_let_chain_hits_query_limit()
    {
        var chain = string.Join(
            "\n",
            Enumerable.Range(1, 25).Select(i => $"  let a{i} = a{i - 1} + a{i - 1}")
        );

        var unit = $$"""
            query q() {
              from o in Order
              group o by o.shop into g
              let a0 = count(g)
            {{chain}}
              select { g.shop; total = a25 }
            }
            """;

        var diagnostics = Filled.Diagnostics(Schema, unit);

        await Assert
            .That(diagnostics.Any(x => x.StartsWith("ORM001", System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task Layered_aggregate_over_grouped_let_collection_compiles_cleanly()
    {
        const string Unit = """
            query q() {
              let totals = (
                from o in Order
                group o by o.shop into g
                select sum(from x in g select x.total)
              )
              let top_two = (
                from o in Order
                group o by o.shop into g
                order by sum(from x in g select x.total) descending
                take 2
                select sum(from x in g select x.total)
              )
              select {
                hi = max(from v in totals where v > 10 select v)
                cnt = count(from v in totals where v > 10)
                min_top = min(from v in top_two where v > 0 select v)
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();
    }

    [Test]
    public async Task Post_group_let_reusing_pre_group_name_tracks_result_records()
    {
        const string Unit = """
            query q() {
              from o in Order
              let items = (from d in Delivery where d.order_id == o.id select { d.id })
              group o by shop = o.shop into g
              let items = (from sh in Shop where sh.id == g.shop.id select { sh.name })
              select { g.shop; items }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();
    }

    [Test]
    public async Task Composite_key_group_allows_reading_parts_and_refuses_whole_with_part_example()
    {
        const string CompositeSchema = """
            module geo

            entity Region {
              country: String
              code: String
              label: String

              rules {
                primary(country, code)
              }
            }

            entity Shop {
              id: Int @primary
              region: Region?
              total: Decimal
            }
            """;

        const string Valid = """
            query q() {
              from s in Shop
              group s by s.region into g
              order by g.region
              select {
                g.region.country
                g.region.code
                n = count(g)
                total = sum(from x in g select x.total)
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(CompositeSchema, Valid)).IsEmpty();
        await Assert.That(Filled.CompileErrors(CompositeSchema, Valid)).IsEmpty();

        const string WholeKey =
            "query q() { from s in Shop group s by s.region into g select { g.region; n = count(g) } }";

        await Assert.That(Filled.Diagnostics(CompositeSchema, WholeKey)).IsEmpty();
        await Assert.That(Filled.CompileErrors(CompositeSchema, WholeKey)).IsEmpty();
        await Assert.That(Filled.Generated(CompositeSchema, WholeKey)).Contains("RegionKey?");

        var scalarWholeDiagnostics = Filled.Diagnostics(
            CompositeSchema,
            "query q() { from s in Shop group s by s.region into g select { x = g.region + 1; n = count(g) } }"
        );

        await Assert
            .That(
                scalarWholeDiagnostics.Any(x =>
                    x.StartsWith("ORM342", System.StringComparison.Ordinal)
                    && x.Contains("g.region.country", System.StringComparison.Ordinal)
                )
            )
            .IsTrue();

        var nonKeyDiagnostics = Filled.Diagnostics(
            CompositeSchema,
            "query q() { from s in Shop group s by s.region into g select { g.region.label; n = count(g) } }"
        );

        await Assert
            .That(
                nonKeyDiagnostics.Any(x => x.StartsWith("ORM616", System.StringComparison.Ordinal))
            )
            .IsTrue();
    }

    [Test]
    public async Task Bytes_grouping_key_and_distinct_count_compile_cleanly()
    {
        const string BytesSchema = """
            module bin

            entity Blob {
              id: Int @primary
              bucket: String
              content: Bytes?
            }
            """;

        const string Units = """
            query by_bytes() {
              from b in Blob
              group b by b.content into g
              select { g.content; n = count(g) }
            }

            query distinct_bytes() {
              from b in Blob
              group b by b.bucket into g
              order by g.bucket
              select { g.bucket; distinct_blobs = count(from x in g select distinct x.content) }
            }
            """;

        await Assert.That(Filled.Diagnostics(BytesSchema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(BytesSchema, Units)).IsEmpty();
    }

    [Test]
    public async Task Post_page_aggregates_and_two_stage_group_paging_compile_cleanly()
    {
        const string Units = """
            query filtered_after_page() {
              from o in Order
              group o by o.shop into g
              order by g.shop ascending
              take 2
              where count(g) >= 3
              select { g.shop; n = count(g); total = sum(from x in g select x.total) }
            }

            query two_stage_paged() {
              from o in Order
              group o by o.shop into g
              order by g.shop ascending
              take 5
              where g.shop.id > 0
              take 2
              select { g.shop; n = count(g) }
            }

            query parameterized_key_conditional_having(divisor: Int, min_orders: Int? = null) {
              from o in Order
              group o by bucket = o.id / divisor into g
              where count(g) >= min_orders when min_orders
              order by g.bucket ascending
              select { g.bucket; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }

    [Test]
    public async Task Kept_json_member_in_group_shape_supports_typed_json_read_inside_aggregate()
    {
        const string Units = """
            query pro_by_status() {
              from o in Order
              group { o.payload } by o.status into g
              order by g.status ascending
              select {
                g.status
                pro = count(from x in g where x.payload["tier"] as String == "pro")
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }

    [Test]
    public async Task Reusing_pre_group_alias_as_group_name_reports_value_alone_instead_of_ORM617()
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            "query q() { from o in Order group o by o.status into o select o.status }"
        );

        await Assert.That(diagnostics).IsNotEmpty();

        await Assert
            .That(diagnostics[0].StartsWith("ORM617", System.StringComparison.Ordinal))
            .IsFalse();
    }

    [Test]
    public async Task Shared_column_single_pk_reference_groups_as_single_key_column()
    {
        const string TenantSchema = """
            module tenant

            session tenant_id: Uuid

            entity Pupil {
              tenant_id: Uuid @default(session.tenant_id)
              id: Int @primary

              rules {
                unique(tenant_id, id)
                postgres::policy(tenant_id == session.tenant_id)
              }
            }

            entity Mark {
              tenant_id: Uuid @default(session.tenant_id)
              id: Int @primary
              pupil: Pupil by (tenant_id shared, id)
              grade: Int

              rules {
                postgres::policy(tenant_id == session.tenant_id)
              }
            }

            entity Room {
              id: Int @primary
              tenant_id: Uuid
              code: String

              rules {
                unique(tenant_id, code)
              }
            }

            entity Booking {
              id: Int @primary
              tenant_id: Uuid
              room: Room by (tenant_id shared, code)
            }
            """;

        const string Unit = """
            query marks_by_pupil() {
              from m in Mark
              group m by m.pupil into g
              order by g.pupil
              select { g.pupil; marks = count(g); total = sum(from x in g select x.grade) }
            }

            query bookings_by_alternate_room_key() {
              from b in Booking
              group b by b.room into g
              order by g.room
              select { g.room.tenant_id; g.room.code; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(TenantSchema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(TenantSchema, Unit)).IsEmpty();

        var generated = Filled.Generated(TenantSchema, Unit);

        await Assert.That(generated).Contains("GROUP BY \"b\".\"tenant_id\", \"b\".\"room_code\"");
    }

    [Test]
    [Arguments(
        "query q(threshold: Decimal? = null) { from o in Order group o by o.shop into g order by g.shop take 2 where count(from x in g where x.total >= threshold) > 0 when threshold select { g.shop; n = count(g) } }"
    )]
    [Arguments(
        "query q() { from o in Order group o by o.shop into g let rev = sum(from x in g select x.total); order by g.shop take 2 where count(from x in g where x.total > rev) > 0 select { g.shop; n = count(g) } }"
    )]
    [Arguments(
        "query q() { from o in Order group o by o.shop into g order by g.shop take 2 let n = count(g); select { g.shop; c = count(from x in g where x.id > n) } }"
    )]
    public async Task Post_page_group_aggregate_with_guarded_param_or_exported_column_reports_ORM618(
        string unit
    )
    {
        var diagnostics = Filled.Diagnostics(Schema, unit);

        await Assert
            .That(diagnostics.Any(x => x.StartsWith("ORM618", System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task Post_page_when_guard_outside_group_aggregate_compiles_cleanly()
    {
        const string Unit = """
            query q(min_orders: Int? = null) {
              from o in Order
              group o by o.shop into g
              order by g.shop
              take 2
              where count(g) >= min_orders when min_orders
              select { g.shop; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();
    }

    [Test]
    public async Task Nested_collection_calling_group_aggregate_with_navigation_join_places_join_in_grouped_block()
    {
        const string Unit = """
            query q() {
              from o in Order
              group o by shop = o.shop into g
              order by g.shop
              select {
                g.shop
                top_orders = (
                  from o2 in Order
                  where o2.shop == g.shop && count(from x in g where x.shop.name == "north") > 0
                  order by o2.id
                  select o2.id
                )
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var generated = Filled.Generated(Schema, Unit);

        var joinIndex = generated.IndexOf("INNER JOIN", System.StringComparison.Ordinal);
        var groupByIndex = generated.IndexOf("GROUP BY", System.StringComparison.Ordinal);

        await Assert.That(joinIndex).IsGreaterThan(-1);
        await Assert.That(groupByIndex).IsGreaterThan(joinIndex);
    }

    [Test]
    public async Task Optional_shared_composite_key_hoists_guarded_part_across_post_group_page()
    {
        const string SharedSchema = """
            module hotel

            entity Room {
              id: Int @primary
              tenant_id: Int
              code: String

              rules {
                unique(tenant_id, code)
              }
            }

            entity OptionalBooking {
              id: Int @primary
              tenant_id: Int
              room: Room? by (tenant_id shared, code)
            }
            """;

        const string Unit = """
            query paged_optional_rooms() {
              from b in OptionalBooking
              group b by b.room into g
              order by g.room
              take 2
              where count(g) > 0
              select { g.room; g.room.tenant_id; g.room.code; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(SharedSchema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(SharedSchema, Unit)).IsEmpty();

        var generated = Filled.Generated(SharedSchema, Unit);

        await Assert.That(generated).Contains("CROSS JOIN LATERAL");
        await Assert.That(generated).Contains("GROUP BY");
    }

    [Test]
    public async Task Column_value_collection_count_works_in_group_key_and_group_query()
    {
        const string Units = """
            query by_tag_count() {
              from o in Order
              group o by tag_count = count(o.tags) into g
              order by g.tag_count
              select { g.tag_count; n = count(g) }
            }

            query tagged_orders_by_shop() {
              from o in Order
              group o by o.shop into g
              order by g.shop
              select { g.shop; tagged = count(from x in g where count(x.tags) > 0) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }

    [Test]
    public async Task Nested_composite_group_key_reports_exact_failing_segment_and_entity()
    {
        const string NestedSchema = """
            module nested

            entity Inner {
              a: Int
              b: Int
              extra: String

              rules {
                primary(a, b)
              }
            }

            entity Outer {
              inner: Inner
              c: Int

              rules {
                primary(inner, c)
              }
            }

            entity Entry {
              id: Int @primary
              outer: Outer
            }
            """;

        var nonKey = Filled.Diagnostics(
            NestedSchema,
            "query q() { from e in Entry group e by e.outer into g select { g.outer.inner.extra; n = count(g) } }"
        );

        var unknown = Filled.Diagnostics(
            NestedSchema,
            "query q() { from e in Entry group e by e.outer into g select { g.outer.inner.missing; n = count(g) } }"
        );

        await Assert
            .That(
                nonKey.Any(x =>
                    x.StartsWith("ORM616", System.StringComparison.Ordinal)
                    && x.Contains("'extra'", System.StringComparison.Ordinal)
                    && x.Contains("g.outer.inner", System.StringComparison.Ordinal)
                )
            )
            .IsTrue();

        await Assert
            .That(
                unknown.Any(x =>
                    x.StartsWith("ORM011", System.StringComparison.Ordinal)
                    && x.Contains("'missing'", System.StringComparison.Ordinal)
                    && x.Contains("'Inner'", System.StringComparison.Ordinal)
                )
            )
            .IsTrue();
    }

    [Test]
    public async Task Unused_post_group_let_before_page_is_not_exported_into_sealed_stage()
    {
        const string Unit = """
            query q(threshold: Decimal) {
              from o in Order
              group o by o.shop into g
              let unused = count(from x in g where x.shop.name == "north" && x.total > threshold)
              order by g.shop ascending
              take 2
              where g.shop.id > 0
              select { g.shop }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var queries = QueriesPart(Filled.Generated(Schema, Unit));

        await Assert.That(queries).DoesNotContain("__g_unused");
        await Assert.That(queries).DoesNotContain("JOIN");
        await Assert.That(queries).DoesNotContain("$2");
        await Assert.That(queries).DoesNotContain("@p2");
        await Assert.That(queries).DoesNotContain("\"north\"");
        await Assert.That(queries).Contains("__writer.Write(1, 0);");
    }

    [Test]
    public async Task Unused_post_page_let_with_group_aggregate_does_not_leak_exports_or_joins()
    {
        const string Unit = """
            query q(threshold: Decimal) {
              from o in Order
              group o by o.shop into g
              order by g.shop ascending
              take 2
              let unused = count(from x in g where x.shop.name == "north" && x.total > threshold)
              select { g.shop }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var queries = QueriesPart(Filled.Generated(Schema, Unit));

        await Assert.That(queries).DoesNotContain("__ga");
        await Assert.That(queries).DoesNotContain("JOIN");
        await Assert.That(queries).DoesNotContain("$1");
        await Assert.That(queries).DoesNotContain("@p1");
    }

    [Test]
    public async Task Count_of_subquery_selecting_group_aggregate_does_not_leak_exports_or_joins()
    {
        const string Unit = """
            query q(threshold: Decimal) {
              from o in Order
              group o by o.shop into g
              order by g.shop ascending
              take 2
              select {
                g.shop
                shops = count(from s in Shop select sum(from x in g where x.shop.name == "north" && x.total > threshold select x.total))
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var queries = QueriesPart(Filled.Generated(Schema, Unit));

        await Assert.That(queries).DoesNotContain("__ga");
        await Assert.That(queries).DoesNotContain("JOIN");
        await Assert.That(queries).DoesNotContain("$1");
        await Assert.That(queries).DoesNotContain("@p1");
    }

    [Test]
    public async Task Named_let_collection_with_group_by_keeps_declaration_scope()
    {
        const string LeakingUnit = """
            query leaking_use_site_let() {
              from s in Shop
              let grouped = (from o in Order group o by o.shop into g where g.shop.id > 0 select { g.shop; leaked = later })
              let later = 99
              select { s.id; c = count(grouped) }
            }
            """;

        const string ValidUnit = """
            query valid_named_group() {
              from s in Shop
              let floor_total = 10.0
              let grouped = (from o in Order group o by o.shop into g where count(g) > 0 select { g.shop; f = floor_total })
              let later = 99
              select { s.id; later; c = count(grouped) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, ValidUnit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, ValidUnit)).IsEmpty();

        var leaking = Filled.Diagnostics(Schema, LeakingUnit);

        await Assert.That(leaking).IsNotEmpty();
    }

    [Test]
    public async Task Scalar_subquery_in_select_reading_group_aggregate_hoists_aggregate_and_compiles()
    {
        const string Units = """
            query scalar_count_reading_group_count() {
              from o in Order
              group o by shop = o.shop into g
              order by g.shop ascending
              select {
                g.shop
                n = count(from o2 in Order where o2.shop == g.shop && count(g) > 0)
                north = any(from o2 in Order where o2.shop == g.shop && count(from x in g where x.shop.name == "north") > 0)
                total_counts = sum(from o2 in Order where o2.shop == g.shop select count(g))
              }
            }

            query distinct_scalar_reading_group_count() {
              from o in Order
              group o by shop = o.shop into g
              order by g.shop ascending
              select distinct {
                g.shop
                n = count(from o2 in Order where o2.shop == g.shop && count(g) > 0)
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();

        var queries = QueriesPart(Filled.Generated(Schema, Units));

        await Assert.That(queries).Contains("__ga");
        await Assert.That(queries).DoesNotContain("AND CAST(count(*)");
        await Assert.That(queries).DoesNotContain("AND count(*)");
    }

    [Test]
    public async Task Subquery_in_having_or_order_by_reading_group_aggregate_reports_ORM618()
    {
        const string HavingUnit = """
            query bad_having() {
              from o in Order
              group o by shop = o.shop into g
              where any(from o2 in Order where o2.shop == g.shop && count(g) > 1)
              select { g.shop }
            }
            """;

        const string OrderUnit = """
            query bad_order() {
              from o in Order
              group o by shop = o.shop into g
              order by count(from o2 in Order where o2.shop == g.shop && count(g) > 1)
              select { g.shop }
            }
            """;

        var havingDiags = Filled.Diagnostics(Schema, HavingUnit);
        var orderDiags = Filled.Diagnostics(Schema, OrderUnit);

        await Assert
            .That(havingDiags.Any(x => x.StartsWith("ORM618", System.StringComparison.Ordinal)))
            .IsTrue();

        await Assert
            .That(orderDiags.Any(x => x.StartsWith("ORM618", System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task Nested_query_group_aggregate_with_when_guarded_param_before_page_reports_ORM618()
    {
        const string RowlessScalarUnit = """
            query bad_scalar(threshold: Decimal? = null) {
              select {
                groups = (
                  from o in Order
                  group o by shop = o.shop into g
                  order by g.shop ascending
                  select {
                    g.shop
                    n = count(from o2 in Order where o2.shop.id == g.shop && count(from x in g where x.total >= threshold) > 0 when threshold)
                  }
                )
              }
            }
            """;

        const string RowlessExistsUnit = """
            query bad_exists(threshold: Decimal? = null) {
              select {
                groups = (
                  from o in Order
                  group o by shop = o.shop into g
                  order by g.shop ascending
                  select {
                    g.shop
                    has_high = any(from o2 in Order where o2.shop.id == g.shop && count(from x in g where x.total >= threshold) > 0 when threshold)
                  }
                )
              }
            }
            """;

        const string FromCollectionNestedWhenUnit = """
            query bad_from_collection(threshold: Decimal? = null) {
              from o in Order
              group o by shop = o.shop into g
              order by g.shop ascending
              select {
                g.shop
                top = (from o2 in Order where o2.shop.id == g.shop && count(from x in g where x.total >= threshold) > 0 when threshold select o2.id)
              }
            }
            """;

        var scalarDiags = string.Join("\n", Filled.Diagnostics(Schema, RowlessScalarUnit));
        var existsDiags = string.Join("\n", Filled.Diagnostics(Schema, RowlessExistsUnit));
        var fromCollectionDiags = Filled.Diagnostics(Schema, FromCollectionNestedWhenUnit);

        await Assert.That(scalarDiags).Contains("ORM618");
        await Assert.That(existsDiags).Contains("ORM618");
        await Assert.That(fromCollectionDiags).IsNotEmpty();
    }

    [Test]
    public async Task Nested_composite_group_key_compares_with_entity_key_and_refuses_partial_alternate_prefix()
    {
        const string NestedSchema = """
            module nested_cmp

            entity Org {
              tenant_id: Int
              code: String

              rules {
                primary(tenant_id, code)
              }
            }

            entity Venue {
              org: Org
              slot: Int

              rules {
                primary(org, slot)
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

            entity Entry {
              id: Int @primary
              venue: Venue
              partial: PartialSlot by (org.tenant_id, code)
            }
            """;

        const string ValidUnits = """
            query match_nested_key(target: Org) {
              from e in Entry
              group e by e.venue into g
              where g.venue.org == target
              select { g.venue.org.tenant_id; g.venue.org.code; g.venue.slot; n = count(g) }
            }

            query read_partial_parts() {
              from e in Entry
              group e by e.partial into g
              select { g.partial.org.tenant_id; g.partial.code; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(NestedSchema, ValidUnits)).IsEmpty();
        await Assert.That(Filled.CompileErrors(NestedSchema, ValidUnits)).IsEmpty();

        var partialSelect = Filled.Diagnostics(
            NestedSchema,
            "query q() { from e in Entry group e by e.partial into g select { x = g.partial.org } }"
        );

        var partialCompareInt = Filled.Diagnostics(
            NestedSchema,
            "query q() { from e in Entry group e by e.partial into g where g.partial.org == 1 select { g.partial.code } }"
        );

        var partialCompareTarget = Filled.Diagnostics(
            NestedSchema,
            "query q(target: Org) { from e in Entry group e by e.partial into g where g.partial.org == target select { g.partial.code } }"
        );

        var partialCountedSubquery = Filled.Diagnostics(
            NestedSchema,
            "query q() { select { n = count(from e in Entry group e by e.partial into g select { x = g.partial.org }) } }"
        );

        await Assert
            .That(
                partialSelect.Any(x =>
                    x.StartsWith("ORM342", System.StringComparison.Ordinal)
                    && x.Contains("g.partial.org.tenant_id", System.StringComparison.Ordinal)
                )
            )
            .IsTrue();

        await Assert
            .That(
                partialCompareTarget.Any(x =>
                    x.StartsWith("ORM342", System.StringComparison.Ordinal)
                    && x.Contains("g.partial.org.tenant_id", System.StringComparison.Ordinal)
                )
            )
            .IsTrue();

        await Assert
            .That(
                partialCountedSubquery.Any(x =>
                    x.StartsWith("ORM342", System.StringComparison.Ordinal)
                    && x.Contains("g.partial.org.tenant_id", System.StringComparison.Ordinal)
                )
            )
            .IsTrue();

        await Assert.That(partialCompareInt).IsNotEmpty();
    }

    [Test]
    public async Task Reference_inside_a_group_key_is_read_by_its_own_parts_when_the_outer_key_holds_more()
    {
        const string OwnPartsSchema = """
            module sub

            entity Org {
              id: Int @primary
              tenant_id: Int

              rules { unique(tenant_id, id) }
            }

            entity Project {
              org: Org by (tenant_id, id)
              no: Int

              rules { primary(org, no) }
            }

            entity Entry {
              id: Int @primary
              project: Project
            }
            """;

        const string Units = """
            query read_org() {
              from e in Entry
              group e by e.project into g
              select { g.project.org; n = count(g) }
            }

            query match_org(k: Org) {
              from e in Entry
              group e by e.project into g
              where g.project.org == k
              select { g.project.no; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(OwnPartsSchema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(OwnPartsSchema, Units)).IsEmpty();
    }

    [Test]
    public async Task Reference_inside_a_group_key_finds_the_part_that_it_shares_with_another_member()
    {
        const string SharedPartSchema = """
            module sub

            entity Org {
              id: Int @primary
              tenant_id: Int
              code: Int

              rules { unique(tenant_id, code) }
            }

            entity Project {
              tenant_id: Int
              org: Org by (tenant_id shared, code)
              no: Int

              rules { primary(tenant_id, org, no) }
            }

            entity Task {
              project: Project
              step: Int

              rules { primary(project, step) }
            }

            entity Entry {
              id: Int @primary
              project: Project
              task: Task?
            }
            """;

        const string Units = """
            query read_org() {
              from e in Entry
              group e by e.project into g
              select { g.project.org; n = count(g) }
            }

            query match_org(k: Org by (tenant_id, code)) {
              from e in Entry
              group e by e.project into g
              where g.project.org == k
              select { g.project.no; n = count(g) }
            }

            query read_nested_org() {
              from e in Entry
              group e by e.task into g
              order by g.task.project.org
              select { g.task.project.org; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(SharedPartSchema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(SharedPartSchema, Units)).IsEmpty();
    }

    [Test]
    public async Task Reference_inside_a_group_key_finds_both_parts_that_one_member_stands_for()
    {
        const string TwiceSharedSchema = """
            module sub

            entity Org {
              id: Int @primary
              a: Int
              b: Int
              c: Int

              rules { unique(a, b, c) }
            }

            entity Project {
              t: Int
              org: Org by (a shared with t, b shared with t, c)
              no: Int

              rules { primary(t, org, no) }
            }

            entity Task {
              project: Project
              step: Int

              rules { primary(project, step) }
            }

            entity Board {
              u: Int
              project: Project by (t shared with u, org.c, no shared with u)
              seq: Int

              rules { primary(u, project, seq) }
            }

            entity Entry {
              id: Int @primary
              project: Project?
              task: Task?
              board: Board?
            }
            """;

        const string Units = """
            query read_org() {
              from e in Entry
              group e by e.project into g
              select { g.project.org; n = count(g) }
            }

            query match_org(k: Org by (a, b, c)) {
              from e in Entry
              group e by e.project into g
              where g.project.org == k
              select { g.project.no; n = count(g) }
            }

            query read_nested_org() {
              from e in Entry
              group e by e.task into g
              order by g.task.project.org
              select { g.task.project.org; n = count(g) }
            }

            query read_row_org() {
              from e in Entry
              select { e.project.org }
            }

            query read_org_twice_over() {
              from e in Entry
              group e by e.board into g
              select { g.board.project.org; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(TwiceSharedSchema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(TwiceSharedSchema, Units)).IsEmpty();
    }

    [Test]
    public async Task Reference_inside_a_group_key_is_refused_without_the_part_that_it_shares()
    {
        const string LackingSchema = """
            module sub

            entity Org {
              id: Int @primary
              tenant_id: Int
              code: Int

              rules { unique(tenant_id, code) }
            }

            entity Slot {
              id: Int @primary
              tenant_id: Int
              other: Int
              org: Org by (tenant_id shared, code)

              rules { unique(other, org.code) }
            }

            entity Entry {
              id: Int @primary
              slot: Slot by (other, org.code)
            }
            """;

        var diagnostics = Filled.Diagnostics(
            LackingSchema,
            "query q() { from e in Entry group e by e.slot into g select { g.slot.org; n = count(g) } }"
        );

        await Assert
            .That(string.Join("\n", diagnostics))
            .Contains("ORM342")
            .And.Contains("g.slot.org.code");
    }

    [Test]
    [Arguments("select { x = g.partial.org }")]
    [Arguments("where g.partial.org == k select { g.partial.code }")]
    [Arguments("order by g.partial.org select { g.partial.code }")]
    [Arguments("select { x = g.partial.org is null }")]
    [Arguments("select { x = count(from y in g select distinct g.partial.org) }")]
    public async Task Reference_inside_a_group_key_that_holds_none_of_its_parts_is_refused(
        string tail
    )
    {
        const string NoPartsSchema = """
            module sub_partial

            entity Org {
              id: Int @primary
              tenant_id: Int

              rules { unique(tenant_id, id) }
            }

            entity Slot {
              id: Int @primary
              org: Org by (tenant_id, id)
              code: String

              rules { unique(org.tenant_id, code) }
            }

            entity Entry {
              id: Int @primary
              partial: Slot by (org.tenant_id, code)
            }
            """;

        var diagnostics = Filled.Diagnostics(
            NoPartsSchema,
            $"query q(k: Org) {{ from e in Entry group e by e.partial into g {tail} }}"
        );

        await Assert
            .That(diagnostics)
            .Contains(x =>
                x.StartsWith("ORM342", System.StringComparison.Ordinal)
                && x.Contains("g.partial.org.tenant_id", System.StringComparison.Ordinal)
            );
    }

    [Test]
    public async Task Layered_aggregate_over_grouped_let_without_single_value_select_is_refused()
    {
        const string WithoutSelectUnit = """
            query bad_without_select() {
              from s in Shop
              let grouped = (from o in Order group o by o.shop into g)
              select { s.id; n = count(from x in grouped where x.id > 0) }
            }
            """;

        const string ShapedSelectUnit = """
            query bad_shaped() {
              from s in Shop
              let grouped = (from o in Order group o by o.shop into g select { g.shop })
              select { s.id; total = sum(from x in grouped select x.shop) }
            }
            """;

        // A query that selects members is a source since 098, but a reference is no value of one.
        var withoutSelectDiags = Filled.Diagnostics(Schema, WithoutSelectUnit);
        var shapedDiags = Filled.Diagnostics(Schema, ShapedSelectUnit);

        await Assert.That(withoutSelectDiags).IsNotEmpty();

        await Assert
            .That(shapedDiags.Any(x => x.StartsWith("ORM687", System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task Group_aggregate_inside_nested_subquery_referencing_nested_alias_reports_ORM618()
    {
        const string DirectAliasUnit = """
            query bad_direct() {
              from o in Order
              group o by shop = o.shop into g
              select {
                g.shop
                n = count(from o2 in Order where count(from x in g where x.total > o2.total) > 0)
              }
            }
            """;

        const string NavigatedAliasUnit = """
            query bad_nav() {
              from o in Order
              group o by shop = o.shop into g
              select {
                g.shop
                n = count(from o2 in Order where count(from x in g where x.total > o2.customer.rate) > 0)
              }
            }
            """;

        const string LetAliasUnit = """
            query bad_let() {
              from o in Order
              group o by shop = o.shop into g
              order by g.shop ascending
              take 2
              select {
                g.shop
                n = count(from o2 in Order let r = o2.customer.rate; where count(from x in g where x.total > r) > 0)
              }
            }
            """;

        const string JoinAliasUnit = """
            query bad_join() {
              from o in Order
              group o by shop = o.shop into g
              select {
                g.shop
                n = count(from o2 in Order join c2 in Customer on c2.id == o2.customer.id where count(from x in g where x.total > c2.rate) > 0)
              }
            }
            """;

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(Schema, DirectAliasUnit)))
            .Contains("ORM618");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(Schema, NavigatedAliasUnit)))
            .Contains("ORM618");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(Schema, LetAliasUnit)))
            .Contains("ORM618");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(Schema, JoinAliasUnit)))
            .Contains("ORM618");
    }

    [Test]
    public async Task Closed_grouped_stage_exporting_scalar_subquery_reading_group_aggregate_hoists_cleanly()
    {
        const string Units = """
            query paged_let_subquery() {
              from o in Order
              group o by shop = o.shop into g
              let busy = count(from o2 in Order where o2.shop == g.shop && count(g) >= 2)
              order by g.shop ascending
              take 2
              where busy > 0
              select { g.shop; busy }
            }

            query layered_let_subquery() {
              from s in Shop
              let counts = (
                from o in Order
                group o by shop = o.shop into g
                select count(from o2 in Order where o2.shop == g.shop && count(g) >= 2)
              )
              select { s.id; n = count(from x in counts where x > 0) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();

        var queries = QueriesPart(Filled.Generated(Schema, Units));

        await Assert.That(queries).Contains("__ga");
        await Assert.That(queries).DoesNotContain("AND CAST(count(*)");
        await Assert.That(queries).DoesNotContain("AND count(*)");
    }

    [Test]
    public async Task All_over_unpaged_grouped_query_with_subquery_reading_group_aggregate_hoists_cleanly()
    {
        const string Unit = """
            query all_groups_with_subquery() {
              select {
                ok = all(
                  from o in Order
                  group o by shop = o.shop into g
                  select count(from o2 in Order where o2.shop == g.shop && count(g) >= 1) > 0
                )
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var queries = QueriesPart(Filled.Generated(Schema, Unit));

        await Assert.That(queries).Contains("__ga");
        await Assert.That(queries).DoesNotContain("AND CAST(count(*)");
        await Assert.That(queries).DoesNotContain("AND count(*)");
    }

    [Test]
    public async Task Distinct_paged_grouped_query_with_scalar_subquery_applies_limit_after_distinct()
    {
        const string Unit = """
            query distinct_paged_scalar() {
              from o in Order
              group o by shop = o.shop into g
              order by g.shop ascending
              take 2
              select distinct {
                g.shop
                n = count(from o2 in Order where o2.shop == g.shop && count(g) > 0)
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var queries = QueriesPart(Filled.Generated(Schema, Unit));

        await Assert.That(queries).Contains("SELECT DISTINCT");
        await Assert.That(queries).DoesNotContain("LIMIT 2) \"o\"");
    }

    [Test]
    public async Task Partial_alternate_key_prefix_on_single_pk_entity_stays_composite()
    {
        const string AltSchema = """
            module single_pk_alt

            entity Org {
              id: Int @primary
              tenant_id: Int
              code: String

              rules {
                unique(tenant_id, code)
              }
            }

            entity PartialSlot {
              id: Int @primary
              org: Org by (tenant_id, code)
              tag: String

              rules {
                unique(org.tenant_id, tag)
              }
            }

            entity Entry {
              id: Int @primary
              partial: PartialSlot by (org.tenant_id, tag)
            }
            """;

        const string ValidUnit = """
            query read_parts() {
              from e in Entry
              group e by e.partial into g
              select { g.partial.org.tenant_id; g.partial.tag; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(AltSchema, ValidUnit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(AltSchema, ValidUnit)).IsEmpty();

        var selectPartial = string.Join(
            "\n",
            Filled.Diagnostics(
                AltSchema,
                "query q() { from e in Entry group e by e.partial into g select { x = g.partial.org } }"
            )
        );

        var compareInt = Filled.Diagnostics(
            AltSchema,
            "query q() { from e in Entry group e by e.partial into g where g.partial.org == 1 select { g.partial.tag } }"
        );

        await Assert.That(selectPartial).Contains("ORM342");
        await Assert.That(selectPartial).Contains("g.partial.org.tenant_id");
        await Assert.That(compareInt).IsNotEmpty();
    }

    [Test]
    public async Task Contextual_into_alias_works_in_group_clause()
    {
        const string Unit = """
            query q() {
              from into in Order
              group into by into.shop into g
              select { g.shop; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();
    }

    [Test]
    public async Task Post_page_and_nested_group_aggregate_with_optional_list_in_reports_ORM618()
    {
        const string PostPageUnit = """
            query bad_post_page(statuses: List<String>? = null) {
              from o in Order
              group o by shop = o.shop into g
              order by g.shop ascending
              take 2
              where count(from x in g where x.status in statuses) > 0 when statuses
              select { g.shop }
            }
            """;

        const string RowlessNestedUnit = """
            query bad_nested(statuses: List<String>? = null) {
              select {
                groups = (
                  from o in Order
                  group o by shop = o.shop into g
                  order by g.shop ascending
                  select {
                    g.shop
                    n = count(from o2 in Order where o2.shop.id == g.shop && count(from x in g where x.status in statuses) > 0 when statuses)
                  }
                )
              }
            }
            """;

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(Schema, PostPageUnit)))
            .Contains("ORM618");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(Schema, RowlessNestedUnit)))
            .Contains("ORM618");
    }

    [Test]
    public async Task Contextual_into_let_and_parameter_keys_work_in_single_and_multi_key_group_by()
    {
        const string Units = """
            query let_into_multi_key() {
              from o in Order
              let into = o.shop.id
              group o by into, o.status into g
              select { g.into; g.status; n = count(g) }
            }

            query let_into_single_key() {
              from o in Order
              let into = o.shop.id
              group o by into into g
              select { g.into; n = count(g) }
            }

            query param_into_named_key(into: Int) {
              from o in Order
              group o by into = into into g
              select { g.into; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();

        var bareParamDiag = string.Join(
            "\n",
            Filled.Diagnostics(
                Schema,
                "query q(into: Int) { from o in Order group o by into into g select { g.into; n = count(g) } }"
            )
        );

        await Assert.That(bareParamDiag).Contains("must be named");
    }

    [Test]
    public async Task Group_aggregate_inside_value_table_collection_query_referencing_element_reports_ORM618()
    {
        const string ValueTableSchema = """
            module vtab

            entity Shop {
              id: Int @primary
              tags: Set<String>(table: "shop_tags")
            }

            entity Order {
              id: Int @primary
              shop: Shop
              status: String
            }
            """;

        const string Unit = """
            query bad_value_table_alias() {
              from o in Order
              group o by shop = o.shop into g
              select {
                g.shop
                n = count(from s in Shop where s.id == g.shop && count(from t in s.tags where count(from x in g where x.status == t) > 0) > 0)
              }
            }
            """;

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(ValueTableSchema, Unit)))
            .Contains("ORM618");
    }

    [Test]
    public async Task Group_aggregate_inside_nested_subquery_reading_grouped_row_map_item_compiles_cleanly()
    {
        const string MapSchema = """
            module mapgrp

            entity Shop {
              id: Int @primary
              name: String
            }

            entity Price {
              id: Int @primary
              order: Order
              code: String
              amount: Decimal

              rules {
                unique(order, code)
              }
            }

            entity Order {
              id: Int @primary
              shop: Shop
              total: Decimal
              prices: Map<String, Price>(key: code)
            }
            """;

        const string Unit = """
            query sibling_subqueries_reading_group_map_item() {
              from o in Order
              group o by shop = o.shop into g
              order by g.shop ascending
              select {
                g.shop
                first_n = count(from s in Shop where s.id == g.shop.id && sum(from x in g where x.prices["usd"]?.amount > 0 select x.total) > 0)
                second_n = count(from s in Shop where s.id == g.shop.id && sum(from x in g where x.prices["usd"]?.amount > 0 select x.total) > 10)
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(MapSchema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(MapSchema, Unit)).IsEmpty();
    }

    [Test]
    public async Task Outer_row_navigation_and_map_item_after_group_in_nested_subquery_reports_ORM618()
    {
        const string OuterNavSchema = """
            module outernav

            entity Region {
              id: Int @primary
              name: String
            }

            entity TagPrice {
              id: Int @primary
              customer: Customer
              code: String
              amount: Decimal

              rules {
                unique(customer, code)
              }
            }

            entity Customer {
              id: Int @primary
              name: String
              region: Region
              prices: Map<String, TagPrice>(key: code)
            }

            entity Order {
              id: Int @primary
              customer: Customer
              shop_id: Int
            }
            """;

        const string NavUnit = """
            query bad_outer_nav() {
              from c in Customer
              select {
                c.id
                groups = (
                  from o in Order
                  group o by o.shop_id into g
                  select { g.shop_id; r = c.region.name; n = count(g) }
                )
              }
            }
            """;

        const string MapUnit = """
            query bad_outer_map() {
              from c in Customer
              select {
                c.id
                groups = (
                  from o in Order
                  group o by o.shop_id into g
                  select { g.shop_id; p = c.prices["usd"]?.amount; n = count(g) }
                )
              }
            }
            """;

        const string ValidOuterLetUnit = """
            query valid_outer_column_and_let() {
              from c in Customer
              let region_name = c.region.name
              select {
                c.id
                groups = (
                  from o in Order
                  group o by o.shop_id into g
                  select { g.shop_id; cname = c.name; r = region_name; n = count(g) }
                )
              }
            }
            """;

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(OuterNavSchema, NavUnit)))
            .Contains("ORM618");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(OuterNavSchema, MapUnit)))
            .Contains("ORM618");

        await Assert.That(Filled.Diagnostics(OuterNavSchema, ValidOuterLetUnit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(OuterNavSchema, ValidOuterLetUnit)).IsEmpty();
    }

    [Test]
    public async Task Nested_let_with_chained_map_item_navigation_inside_group_aggregate_reports_ORM618()
    {
        const string MapNavSchema = """
            module mapnav

            entity Currency {
              id: Int @primary
              code: String
            }

            entity Region {
              id: Int @primary
              prices: Map<String, RegionPrice>(key: code)
            }

            entity RegionPrice {
              id: Int @primary
              region: Region
              code: String
              amount: Decimal

              rules {
                unique(region, code)
              }
            }

            entity ShopPrice {
              id: Int @primary
              shop: Shop
              code: String
              currency: Currency

              rules {
                unique(shop, code)
              }
            }

            entity Shop {
              id: Int @primary
              region: Region
              prices: Map<String, ShopPrice>(key: code)
            }

            entity Order {
              id: Int @primary
              shop: Shop
              status: String
              total: Decimal
            }
            """;

        const string ItemNavUnit = """
            query bad_item_nav() {
              from o in Order
              group o by shop = o.shop into g
              select {
                g.shop
                n = count(
                  from s in Shop
                  let cur = s.prices["usd"]?.currency.code
                  where s.id == g.shop && count(from x in g where x.status == cur) > 0
                )
              }
            }
            """;

        const string OwnedNavUnit = """
            query bad_owned_nav() {
              from o in Order
              group o by shop = o.shop into g
              select {
                g.shop
                n = count(
                  from s in Shop
                  let amt = s.region.prices["usd"]?.amount
                  where s.id == g.shop && count(from x in g where x.total > amt) > 0
                )
              }
            }
            """;

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(MapNavSchema, ItemNavUnit)))
            .Contains("ORM618");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(MapNavSchema, OwnedNavUnit)))
            .Contains("ORM618");
    }

    [Test]
    public async Task Outer_collection_navigation_compared_reference_map_keyed_by_group_and_shape_join_after_group_report_ORM618()
    {
        const string RichOuterSchema = """
            module richouter

            entity Country {
              id: Int @primary
              name: String
            }

            entity Region {
              id: Int @primary
              country: Country
              name: String
              orders: Set<Order>
            }

            entity TagPrice {
              id: Int @primary
              customer: Customer
              region: Region
              code: String
              amount: Decimal

              rules {
                unique(customer, code)
              }
            }

            entity Customer {
              id: Int @primary
              name: String
              region: Region
              orders: Set<Order>
              prices: Map<String, TagPrice>(key: code)
            }

            entity Order {
              id: Int @primary
              customer: Customer
              region: Region
              code: String
              shop_id: Int
            }
            """;

        const string NavCollectionUnit = """
            query bad_nav_collection() {
              from c in Customer
              select {
                c.id
                groups = (
                  from o in Order
                  group o by o.shop_id into g
                  select { g.shop_id; n = count(c.region.orders) }
                )
              }
            }
            """;

        const string LetNavCollectionUnit = """
            query bad_let_nav_collection() {
              from c in Customer
              let reg_orders = c.region.orders
              select {
                c.id
                groups = (
                  from o in Order
                  group o by o.shop_id into g
                  select { g.shop_id; n = count(reg_orders) }
                )
              }
            }
            """;

        const string ComparedRefUnit = """
            query bad_compared_ref(country_id: Int) {
              from c in Customer
              select {
                c.id
                groups = (
                  from o in Order
                  group o by o.shop_id into g
                  where c.region.country == country_id
                  select { g.shop_id; n = count(g) }
                )
              }
            }
            """;

        const string MapKeyedByGroupUnit = """
            query bad_map_keyed_by_group() {
              from c in Customer
              select {
                c.id
                groups = (
                  from o in Order
                  group o by o.code into g
                  select { g.code; p = c.prices[g.code]?.amount; n = count(g) }
                )
              }
            }
            """;

        const string ShapeToOneUnit = """
            query bad_shape_to_one() {
              from c in Customer
              let usd = c.prices["usd"]
              select {
                c.id
                groups = (
                  from o in Order
                  group o by o.shop_id into g
                  select { g.shop_id; item = usd { region: { name } }; n = count(g) }
                )
              }
            }
            """;

        const string ValidDirectOuterUnit = """
            query valid_direct_outer() {
              from c in Customer
              let usd = c.prices["usd"]
              select {
                c.id
                groups = (
                  from o in Order
                  group o by o.shop_id into g
                  select {
                    g.shop_id
                    direct_orders = count(c.orders)
                    item = usd { amount }
                    n = count(g)
                  }
                )
              }
            }
            """;

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(RichOuterSchema, NavCollectionUnit)))
            .Contains("ORM618");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(RichOuterSchema, LetNavCollectionUnit)))
            .Contains("ORM618");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(RichOuterSchema, ComparedRefUnit)))
            .Contains("ORM618");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(RichOuterSchema, MapKeyedByGroupUnit)))
            .Contains("ORM618");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(RichOuterSchema, ShapeToOneUnit)))
            .Contains("ORM618");

        await Assert.That(Filled.Diagnostics(RichOuterSchema, ValidDirectOuterUnit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(RichOuterSchema, ValidDirectOuterUnit)).IsEmpty();
    }

    [Test]
    public async Task Group_aggregate_over_outer_columns_alone_in_correlated_subquery_reports_ORM618()
    {
        const string OuterSumUnit = """
            query bad_outer_sum() {
              from c in Customer
              select {
                c.name
                by_status = (
                  from o in c.orders
                  group o by o.status into g
                  select { g.status; total = sum(from x in g select c.id) }
                )
              }
            }
            """;

        const string OuterDistinctUnit = """
            query bad_outer_distinct() {
              from c in Customer
              select {
                c.name
                by_status = (
                  from o in c.orders
                  group o by o.status into g
                  select { g.status; n = count(from x in g select distinct c.id) }
                )
              }
            }
            """;

        const string OuterFilterUnit = """
            query bad_outer_filter() {
              from c in Customer
              select {
                c.name
                by_status = (
                  from o in c.orders
                  group o by o.status into g
                  select { g.status; n = count(from x in g where c.id > 0) }
                )
              }
            }
            """;

        const string ValidMixedUnit = """
            query valid_mixed_outer_and_inner() {
              from c in Customer
              select {
                c.name
                by_status = (
                  from o in c.orders
                  group o by o.status into g
                  select { g.status; total = sum(from x in g select x.total + c.rate) }
                )
              }
            }
            """;

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(Schema, OuterSumUnit)))
            .Contains("ORM618");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(Schema, OuterDistinctUnit)))
            .Contains("ORM618");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(Schema, OuterFilterUnit)))
            .Contains("ORM618");

        await Assert.That(Filled.Diagnostics(Schema, ValidMixedUnit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, ValidMixedUnit)).IsEmpty();
    }

    [Test]
    public async Task Group_payload_referencing_outer_row_alias_reports_ORM616()
    {
        const string Unit = """
            query bad_outer_payload() {
              from c in Customer
              select {
                c.name
                by_status = (
                  from o in c.orders
                  group c by o.status into g
                  select { g.status; n = count(g) }
                )
              }
            }
            """;

        await Assert.That(string.Join("\n", Filled.Diagnostics(Schema, Unit))).Contains("ORM616");
    }

    [Test]
    public async Task Post_group_let_shadowing_pre_group_let_reports_value_has_no_members_not_ORM617()
    {
        const string Unit = """
            query shadowed_let_member() {
              from o in Order
              let total = o.total
              group o by o.shop into g
              let total = sum(from x in g select x.total)
              select { g.shop; x = total.foo }
            }
            """;

        var diags = string.Join("\n", Filled.Diagnostics(Schema, Unit));

        await Assert.That(diags).Contains("is a value, which has no members");
        await Assert.That(diags).DoesNotContain("ORM617");
    }

    [Test]
    public async Task Table_collection_contains_with_navigated_sought_in_grouped_query_joins_inside_exists()
    {
        const string TableContainsSchema = """
            module shop

            entity Region {
              id: Int @primary
              code: String
            }

            entity Customer {
              id: Int @primary
              region: Region
              tags: Set<String>(table: "customer_tags")
            }

            entity Order {
              id: Int @primary
              status: String
            }
            """;

        const string Unit = """
            query grouped_table_contains() {
              from c in Customer
              select {
                c.id
                groups = (
                  from o in Order
                  group o by o.status into g
                  where c.region.code in c.tags
                  select {
                    g.status
                    has_code = c.region.code in c.tags
                    n = count(g)
                  }
                )
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(TableContainsSchema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(TableContainsSchema, Unit)).IsEmpty();

        var sql = QueriesPart(Filled.Generated(TableContainsSchema, Unit));

        // The navigation join for c.region must live inside the EXISTS subquery over customer_tags,
        // never leaked into the outer GROUP BY block (which would fail PostgreSQL with ungrouped column).
        var groupByIndex = sql.IndexOf("GROUP BY", System.StringComparison.Ordinal);

        var fromOrderIndex = sql.IndexOf(
            "FROM \"shop\".\"order\"",
            System.StringComparison.Ordinal
        );

        var betweenFromAndGroupBy = sql.Substring(fromOrderIndex, groupByIndex - fromOrderIndex);

        await Assert.That(betweenFromAndGroupBy).DoesNotContain("JOIN \"shop\".\"region\"");
        await Assert.That(sql).Contains("EXISTS (SELECT 1 FROM \"shop\".\"customer_tags\"");
        await Assert.That(sql).Contains("INNER JOIN \"shop\".\"region\"");
    }

    [Test]
    public async Task Guarded_when_map_item_navigation_after_group_is_allowed_in_scalar_subquery()
    {
        const string GuardedMapSchema = """
            module shop

            entity Region {
              id: Int @primary
              code: String
            }

            entity Customer {
              id: Int @primary
              prices: Map<String, Price>(key: code)
            }

            entity Price {
              id: Int @primary
              customer: Customer
              region: Region
              code: String
              amount: Decimal

              rules {
                unique(customer, code)
              }
            }

            entity Order {
              id: Int @primary
              status: String
            }
            """;

        const string Unit = """
            query guarded_map_nav_after_group(region_code: String? = null) {
              from c in Customer
              where any(
                from o in Order
                group o by o.status into g
                where c.prices["usd"]?.region.code == region_code
              ) when region_code
              select { c.id }
            }
            """;

        await Assert.That(Filled.Diagnostics(GuardedMapSchema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(GuardedMapSchema, Unit)).IsEmpty();

        var sql = QueriesPart(Filled.Generated(GuardedMapSchema, Unit));

        await Assert.That(sql).Contains("LEFT JOIN \\\"shop\\\".\\\"region\\\"");
        await Assert.That(sql).Contains("GROUP BY");
    }

    [Test]
    public async Task Nested_grouped_subquery_reusing_pre_group_alias_reports_inner_group_in_ORM617()
    {
        const string Unit = """
            query nested_pre_group_alias() {
              from o in Order
              group o by o.status into outer_g
              select {
                outer_g.status
                n = count(
                  from o in Order
                  group o by o.status into inner_g
                  where o.total > 0
                )
              }
            }
            """;

        var diags = string.Join("\n", Filled.Diagnostics(Schema, Unit));

        await Assert.That(diags).Contains("ORM617");
        await Assert.That(diags).Contains("from o in inner_g");
    }

    [Test]
    public async Task Caller_join_from_owned_collection_stays_reserved_for_later_nested_aliases()
    {
        const string OwnedAliasSchema = """
            module shop

            entity Region {
              id: Int @primary
              code: String
              tags: Set<String>(table: "region_tags")
            }

            entity Customer {
              id: Int @primary
              region: Region
            }

            entity Order {
              id: Int @primary
              customer: Customer
              status: String
              total: Decimal
            }
            """;

        const string Unit = """
            query owned_join_alias_kept() {
              from o in Order
              where any(o.customer.region.tags)
              group o by o.status into g
              select {
                g.status
                matched = count(
                  from customer in Customer
                  where customer.id > 0 && count(from x in g where x.customer.region.code == "us") > 0
                )
                other = count(
                  from region in Region
                  where region.code == "us"
                )
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(OwnedAliasSchema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(OwnedAliasSchema, Unit)).IsEmpty();

        var sql = QueriesPart(Filled.Generated(OwnedAliasSchema, Unit));

        // The caller join aliases ("customer" and "customer.region") must remain reserved so nested FROM aliases
        // disambiguate cleanly rather than colliding with the enclosing query's joins.
        await Assert.That(sql).Contains("FROM \"shop\".\"customer\" \"customer#2\"");
    }

    [Test]
    public async Task Group_shape_with_whole_row_reports_ORM616_without_crashing_generator()
    {
        const string Unit = """
            query bad_whole_row_in_shape() {
              from o in Order
              group { o; v = o.total } by o.shop into g
              select { g.shop; n = count(g) }
            }

            query sibling_unit_still_generates() {
              from o in Order
              select { o.id }
            }
            """;

        var diags = string.Join("\n", Filled.Diagnostics(Schema, Unit));

        await Assert.That(diags).Contains("ORM616");
        await Assert.That(diags).Contains("group o by");
        await Assert.That(diags).DoesNotContain("CS8785");
    }

    [Test]
    public async Task Select_aggregate_alone_in_grouped_query_reports_record_required_not_pre_group()
    {
        const string Unit = """
            query bad_select_count_alone() {
              from o in Order
              group o by o.shop into g
              select count(g)
            }
            """;

        var diags = string.Join("\n", Filled.Diagnostics(Schema, Unit));

        await Assert.That(diags).Contains("a query selects the row or a record");
        await Assert.That(diags).DoesNotContain("was before 'group'");
    }

    [Test]
    public async Task Group_shape_enforces_090_line_end_and_semicolon_separators()
    {
        const string CommaUnit = """
            query comma_in_group_shape() {
              from o in Order
              group { o.total, o.status } by o.shop into g
              select { g.shop; n = count(g) }
            }
            """;

        const string MissingSeparatorUnit = """
            query missing_sep_in_group_shape() {
              from o in Order
              group { o.total o.status } by o.shop into g
              select { g.shop; n = count(g) }
            }
            """;

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(Schema, CommaUnit)))
            .Contains("ORM656");

        await Assert
            .That(string.Join("\n", Filled.Diagnostics(Schema, MissingSeparatorUnit)))
            .Contains("ORM655");
    }

    [Test]
    public async Task Dialect_lowering_seals_grouped_blocks_only_for_the_dialect_that_needs_it()
    {
        const string HavingDecimalUnit = """
            query having_decimal_only() {
              from o in Order
              group o by shop = o.shop into g
              where sum(from x in g select x.total) >= 10.0
              select { g.shop; n = count(g) }
            }
            """;

        const string FittedSelectUnit = """
            query fitted_select_only() {
              from o in Order
              group o by shop = o.shop into g
              select { g.shop; ticket = sum(from x in g select x.total) / count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, HavingDecimalUnit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, HavingDecimalUnit)).IsEmpty();

        var havingSql = QueriesPart(Filled.Generated(Schema, HavingDecimalUnit));

        // PostgreSQL keeps a direct HAVING clause with no derived wrapper, whereas SQLite seals for Decimal isolation.
        var havingSplit = havingSql.IndexOf("_SqlSqlite :", System.StringComparison.Ordinal);

        var havingPg = havingSql.Substring(0, havingSplit);
        var havingSqlite = havingSql.Substring(havingSplit);

        await Assert
            .That(havingPg)
            .Contains("FROM \"shop\".\"order\" \"o\" GROUP BY \"o\".\"shop_id\" HAVING ");

        await Assert.That(havingPg).DoesNotContain("\"__ga");
        await Assert.That(havingSqlite).Contains("AS \"__ga");

        await Assert.That(Filled.Diagnostics(Schema, FittedSelectUnit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, FittedSelectUnit)).IsEmpty();

        var fittedSql = QueriesPart(Filled.Generated(Schema, FittedSelectUnit));

        // PostgreSQL seals for FitExpr (__value), whereas SQLite keeps a direct grouped SELECT with no derived wrapper.
        var fittedSplit = fittedSql.IndexOf("_SqlSqlite :", System.StringComparison.Ordinal);

        var fittedPg = fittedSql.Substring(0, fittedSplit);
        var fittedSqlite = fittedSql.Substring(fittedSplit);

        await Assert.That(fittedPg).Contains("AS \"__ga");

        await Assert
            .That(fittedSqlite)
            .Contains("FROM \"shop.order\" \"o\" GROUP BY \"o\".\"shop_id\"");

        await Assert.That(fittedSqlite).DoesNotContain("\"__ga");
    }

    [Test]
    public async Task When_guarded_decimal_aggregate_in_having_emits_guarded_hoist_for_sqlite_and_direct_having_for_postgres()
    {
        const string Unit = """
            query guarded_having(status: String? = null) {
              from o in Order
              group o by shop = o.shop into g
              where sum(from x in g where x.status == status select x.total) >= 10.0 when status
              order by g.shop ascending
              select { g.shop; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();

        var generated = QueriesPart(Filled.Generated(Schema, Unit));

        await Assert.That(generated).Contains("DialectId.PostgreSql");
        await Assert.That(generated).Contains("DialectId.Sqlite");
        await Assert.That(generated).Contains("__sql.Append(\"NULL\")");
    }

    [Test]
    public async Task Select_distinct_works_when_pre_group_or_group_alias_is_named_distinct()
    {
        const string Units = """
            query pre_group_distinct_alias() {
              from distinct in Order
              group distinct by distinct.shop into g
              select distinct { g.shop }
            }

            query group_distinct_alias() {
              from o in Order
              group o by o.shop into distinct
              select distinct { distinct.shop }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();

        var sql = QueriesPart(Filled.Generated(Schema, Units));

        await Assert.That(sql).Contains("SELECT DISTINCT");
    }

    [Test]
    public async Task Postgres_dialect_lowering_seals_json_value_and_map_count_wrapping_group_aggregates()
    {
        const string MapSchema = """
            module shop

            entity Order {
              id: Int @primary
              shop: Int
              labels: Map<String, String>
            }
            """;

        const string Units = """
            query json_over_agg(a: Json, b: Json) {
              from o in Order
              group o by o.shop into g
              select {
                g.shop
                label = (count(g) > 1 ? a : b)["k"] as String
              }
            }

            query map_count_over_agg(m1: Map<String, String>, m2: Map<String, String>) {
              from o in Order
              group o by o.shop into g
              let chosen = count(g) > 1 ? m1 : m2
              select {
                g.shop
                c = count(chosen)
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(MapSchema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(MapSchema, Units)).IsEmpty();

        var generated = QueriesPart(Filled.Generated(MapSchema, Units));

        // PostgreSQL hoists count(g) into __ga0 before wrapping in __json or jsonb_object_keys subqueries.
        await Assert.That(generated).Contains("CAST(count(*) AS integer) AS \"__ga0\"");
        await Assert.That(generated).Contains("jsonb_object_keys");
    }

    [Test]
    public async Task Reference_group_key_projects_typed_key_and_enforces_key_comparisons()
    {
        const string ValidUnits = """
            query by_shop(target: Shop) {
              from o in Order
              group o by o.shop into g
              where g.shop == target && g.shop.id > 0
              select { g.shop; shop_id = g.shop.id; n = count(g) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, ValidUnits)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, ValidUnits)).IsEmpty();
        await Assert.That(Filled.Generated(Schema, ValidUnits)).Contains("ShopKey Shop");

        var plainCompare = string.Join(
            "\n",
            Filled.Diagnostics(
                Schema,
                "query bad() { from o in Order group o by o.shop into g where g.shop == 1 select { g.shop } }"
            )
        );

        await Assert.That(plainCompare).Contains("ORM634");
        await Assert.That(plainCompare).Contains("g.shop.id");
    }

    [Test]
    public async Task A_computed_member_has_parentheses_where_an_operator_reads_it()
    {
        const string Sales = """
            module shop

            entity Sale { id: Int @primary; kind: Int; low: Int; high: Int; weight: Float; scale: Float; total: Double; open: Bool }
            """;

        const string Units = """
            query computed() {
              from s in Sale
              group { s.total; gap = s.low - s.high; ratio = s.weight / s.scale; either = s.low > s.high || s.open } by s.kind into g
              select {
                g.kind
                negated = sum(from x in g select -x.gap)
                divided = sum(from x in g select x.total / x.ratio)
                neither = count(from x in g where !x.either)
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(Sales, Units)).IsEmpty();

        var generated = Filled.Generated(Sales, Units);

        await Assert.That(generated).Contains("sum(- (\"s\".\"low\" - \"s\".\"high\"))");

        await Assert
            .That(generated)
            .Contains("NOT (\"s\".\"low\" > \"s\".\"high\" OR \"s\".\"open\")");

        // PostgreSQL writes the cast, which holds the division, and SQLite writes nothing for it.
        await Assert
            .That(generated)
            .Contains(
                "\"s\".\"total\" / CAST(\"s\".\"weight\" / \"s\".\"scale\" AS double precision)"
            );

        await Assert
            .That(generated)
            .Contains("\"s\".\"total\" / (\"s\".\"weight\" / \"s\".\"scale\")");
    }

    private static string QueriesPart(string generated) =>
        generated.Substring(
            generated.IndexOf("class ShopQueries", System.StringComparison.Ordinal)
        );
}
