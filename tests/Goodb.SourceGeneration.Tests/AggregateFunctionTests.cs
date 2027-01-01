using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 087 (Part 1, #23): aggregates as functions (<c>count</c>, <c>any</c>, <c>all</c>, <c>sum</c>, <c>average</c>, <c>min</c>, <c>max</c>).</summary>
public sealed class AggregateFunctionTests
{
    private const string Schema = """
        module shop;

        entity Customer {
          id: Int @primary;
          name: String;
          minimum: Decimal;
          orders: Set<Order>;
        }

        entity Order {
          id: Int @primary;
          customer: Customer;
          total: Decimal;
          paid: Bool;
          status: String;
          code: String?;
        }

        entity Product {
          id: Int @primary;
          name: String;
          tags: Set<String>;
        }
        """;

    [Test]
    public async Task All_table_forms_compile_without_diagnostics()
    {
        const string Units = """
            query active_customers() {
              from c in Customer
              where any(c.orders)
              select { c.id; orders = count(c.orders) }
            }

            query paid_customer_orders() {
              from c in Customer
              where any(from o in c.orders where o.paid)
              select { c.id; paid_orders = count(from o in c.orders where o.paid) }
            }

            query high_value_customers(minimum: Decimal) {
              from c in Customer
              where all(from o in c.orders select o.total >= minimum)
              select c
            }

            query customer_order_stats() {
              from c in Customer
              select {
                c.id
                total = sum(from o in c.orders select o.total)
                mean = average(from o in c.orders select o.total)
                smallest = min(from o in c.orders select o.total)
                largest = max(from o in c.orders select o.total)
              }
            }

            query paid_order_count() {
              select count(from o in Order where o.paid)
            }

            query distinct_codes() {
              from c in Customer
              select { c.id; codes = count(from o in c.orders select distinct o.code) }
            }

            query product_tag_counts() {
              from p in Product
              where starts_with(p.name, "A") && "sale" in p.tags
              select { p.id; tags = count(p.tags) }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }

    [Test]
    public async Task Aggregate_names_stay_free_as_identifiers()
    {
        const string FreeSchema = """
            module count;

            entity Metric {
              id: Int @primary;
              count: Int;
              any: Bool;
              all: Bool;
              sum: Decimal;
              average: Decimal;
              min: Int;
              max: Int;
              items: Set<Item>;
            }

            entity Item {
              id: Int @primary;
              metric: Metric;
              value: Int;
            }
            """;

        const string Units = """
            query count(count: Int, any: Bool, min: Int, max: Int) {
              from sum in Metric
              let average = count(sum.items)
              where count(sum.items) == count && !any(sum.items) && sum.min == min && sum.max == max && sum.any == any
              select {
                count = average
                any = any(sum.items)
                all = all(from all in sum.items select all.value > 0)
                sum = sum(from item in sum.items select item.value)
                average = average(from item in sum.items select item.value)
                min = min(from item in sum.items select item.value)
                max = max(from item in sum.items select item.value)
              }
            }
            """;

        await Assert.That(Filled.Diagnostics(FreeSchema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(FreeSchema, Units)).IsEmpty();
    }

    [Test]
    [Arguments("select distinct (c.id as String) ?? \"\"")]
    [Arguments("select distinct(c.name)")]
    [Arguments("select distinct (c.minimum + 1) * 2")]
    public async Task Distinct_before_a_parenthesis_is_not_a_call(string select)
    {
        var units = $"query q() {{ select {{ n = count(from c in Customer {select}) }} }}";

        await Assert.That(Filled.Diagnostics(Schema, units)).IsEmpty();
        await Assert.That(Filled.Generated(Schema, units)).Contains("DISTINCT");
    }

    [Test]
    public async Task Where_and_order_by_stand_before_a_parenthesis()
    {
        const string Units = """
            query q(size: Int) {
              from c in Customer
              where(c.id > 0)
              order by(c.name)
              take size
              select c
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
    }

    [Test]
    public async Task A_declared_function_named_distinct_is_still_called_after_select()
    {
        const string Function =
            "\nfunction distinct(value: Int): Int = postgres::\"abs\", sqlite::\"abs\";\n";

        var units = "query q() { select { n = count(from c in Customer select distinct(c.id)) } }";
        var generated = Filled.Generated(Schema + Function, units);

        await Assert.That(Filled.Diagnostics(Schema + Function, units)).IsEmpty();
        await Assert.That(generated).Contains("abs");
        await Assert.That(generated).DoesNotContain("DISTINCT");
    }

    [Test]
    public async Task A_query_without_from_tells_the_word_distinct_from_the_declared_function()
    {
        const string Function =
            "\nfunction distinct(value: Int): Int = postgres::\"abs\", sqlite::\"abs\";\n";
        const string Units = "query q() { select distinct(1) }";

        var refused = Filled.Diagnostics(Schema, Units);

        await Assert.That(refused[0]).Contains("'distinct' belongs to a query with 'from'");
        await Assert.That(Filled.Diagnostics(Schema + Function, Units)).IsEmpty();
    }

    [Test]
    [Arguments("count")]
    [Arguments("any")]
    [Arguments("all")]
    [Arguments("sum")]
    [Arguments("average")]
    [Arguments("min")]
    [Arguments("max")]
    public async Task A_schema_function_with_an_aggregate_name_is_refused_with_ORM614(string name)
    {
        var diagnostics = Filled.Diagnostics(
            Schema + $"\nfunction {name}(x: Int): Int = \"{name}\";\n",
            "query q() { from c in Customer select c }"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM614");
        await Assert.That(diagnostics[0]).Contains($"'{name}'");
    }

    [Test]
    [Arguments("from c in Customer select { n = c.orders.Count() }", "count(c.orders)")]
    [Arguments("from c in Customer where c.orders.Any() select c", "any(c.orders)")]
    [Arguments(
        "from c in Customer select { n = c.orders.Count(o => o.paid) }",
        "count(from o in c.orders where o.paid)"
    )]
    [Arguments(
        "from c in Customer where c.orders.Any(o => o.paid) select c",
        "any(from o in c.orders where o.paid)"
    )]
    [Arguments(
        "from c in Customer where c.orders.All(o => o.total >= c.minimum) select c",
        "all(from o in c.orders select o.total >= c.minimum)"
    )]
    [Arguments(
        "from c in Customer select { n = c.orders.Sum(o => o.total) }",
        "sum(from o in c.orders select o.total)"
    )]
    [Arguments(
        "from c in Customer select { n = c.orders.Average(o => o.total) }",
        "average(from o in c.orders select o.total)"
    )]
    [Arguments(
        "from c in Customer select { n = c.orders.Min(o => o.total) }",
        "min(from o in c.orders select o.total)"
    )]
    [Arguments(
        "from c in Customer select { n = c.orders.Max(o => o.total) }",
        "max(from o in c.orders select o.total)"
    )]
    [Arguments(
        "select (from o in Order where o.paid select o).Count()",
        "count(from o in Order where o.paid)"
    )]
    [Arguments("from p in Product select { n = p.tags.Count() }", "count(p.tags)")]
    public async Task Removed_method_forms_report_ORM105_with_new_syntax(
        string body,
        string expectedReplacement
    )
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {body} }}");

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith("ORM105");
        await Assert.That(diagnostics[0]).Contains(expectedReplacement);
    }

    [Test]
    [Arguments("from c in Customer select { n = count() }", "ORM610")]
    [Arguments("from c in Customer select { n = count(c.orders, c.orders) }", "ORM610")]
    [Arguments("from c in Customer select { n = count((from o in c.orders select o)) }", "ORM610")]
    [Arguments("from c in Customer select { n = sum(c.orders) }", "ORM610")]
    [Arguments("from c in Customer select { n = sum(from o in c.orders) }", "ORM610")]
    [Arguments("from c in Customer select { n = sum(from o in c.orders select o) }", "ORM610")]
    [Arguments("from c in Customer where all(c.orders) select c", "ORM610")]
    [Arguments("from c in Customer where all(from o in c.orders) select c", "ORM610")]
    [Arguments("from c in Customer select { n = count(c) }", "ORM619")]
    [Arguments("from c in Customer select { n = sum(c.minimum) }", "ORM610")]
    [Arguments("from c in Customer select { n = count(1) }", "ORM610")]
    [Arguments(
        "from c in Customer where all(from o in c.orders select o.total) select c",
        "ORM611"
    )]
    [Arguments(
        "from c in Customer select { n = sum(from o in c.orders select o.status) }",
        "ORM611"
    )]
    [Arguments(
        "from c in Customer select { n = average(from o in c.orders select o.status) }",
        "ORM611"
    )]
    [Arguments("from c in Customer select { n = min(from o in c.orders select o.paid) }", "ORM611")]
    [Arguments("from c in Customer select { n = max(from o in c.orders select o.paid) }", "ORM611")]
    [Arguments("from p in Product where any(p.tags) select p", "ORM613")]
    [Arguments("from p in Product select { n = sum(p.tags) }", "ORM613")]
    [Arguments(
        "from p in Product select { n = count(from t in p.tags where t == \"a\") }",
        "ORM613"
    )]
    [Arguments("from o in Order select { n = count(distinct o.customer) }", "ORM610")]
    public async Task Invalid_aggregate_calls_report_expected_diagnostics(string body, string id)
    {
        var diagnostics = Filled.Diagnostics(Schema, $"query q() {{ {body} }}");

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith(id);
    }

    [Test]
    public async Task Aggregates_are_refused_in_check_policy_index_mutation_and_row_locks()
    {
        var inCheck = Filled.Diagnostics(
            "module shop; @check(\"count(orders) > 0\") entity C { id: Int @primary; orders: Set<O>; } entity O { id: Int @primary; c: C; }",
            ""
        );

        var inPolicy = Filled.Diagnostics(
            "module shop; @postgres::policy(any(orders)) entity C { id: Int @primary; orders: Set<O>; } entity O { id: Int @primary; c: C; }",
            ""
        );

        var inIndex = Filled.Diagnostics(
            "module shop; @index(name, where: count(orders) > 0) entity C { id: Int @primary; name: String; orders: Set<O>; } entity O { id: Int @primary; c: C; }",
            ""
        );

        var inDefault = Filled.Diagnostics(
            "module shop; entity C { id: Int @primary; n: Int @default(count(from o in O)); } entity O { id: Int @primary; }",
            ""
        );

        var inDefaultEmpty = Filled.Diagnostics(
            "module shop; entity C { id: Int @primary; n: Int @default(count()); }",
            ""
        );

        var inMutation = Filled.Diagnostics(
            Schema,
            "mutation m() { delete Customer c where any(c.orders) }"
        );

        var inMutationQuery = Filled.Diagnostics(
            Schema,
            "mutation m() { delete Customer c where count(from o in c.orders where o.paid) > 0 }"
        );

        var inRowLock = Filled.Diagnostics(
            Schema,
            "query q() { from c in Customer lock c to delete select { n = count(c.orders) } }"
        );

        var valueCollectionInMutation = Filled.Diagnostics(
            Schema,
            "mutation m() { delete Product p where count(p.tags) == 0 }"
        );

        var valueCollectionInRowLock = Filled.Diagnostics(
            Schema,
            "query q() { from p in Product where count(p.tags) > 0 lock p to delete select p }"
        );

        await Assert.That(inCheck[0]).StartsWith("ORM612");
        await Assert.That(inPolicy[0]).StartsWith("ORM612");
        await Assert.That(inIndex[0]).StartsWith("ORM612");
        await Assert.That(inDefault[0]).StartsWith("ORM612");
        await Assert.That(inDefaultEmpty[0]).StartsWith("ORM612");
        await Assert.That(inMutation[0]).StartsWith("ORM612");
        await Assert.That(inMutationQuery[0]).StartsWith("ORM612");
        await Assert.That(inRowLock[0]).StartsWith("ORM491").And.Contains("'count'");
        await Assert.That(valueCollectionInMutation).IsEmpty();
        await Assert.That(valueCollectionInRowLock).IsEmpty();
    }

    [Test]
    public async Task Layered_aggregate_over_distinct_read_values_respects_outer_select_and_distinct()
    {
        const string ReadValuesSchema = """
            module shop;

            entity Customer {
              id: Int @primary;
              notes: Set<String>(from: Note, value: text);
            }

            entity Note {
              id: Int @primary;
              customer: Customer;
              text: String;
            }
            """;

        var distinctCountSql = Filled.Generated(
            ReadValuesSchema,
            "query q() { from c in Customer select { n = count(from x in c.notes select distinct length(x)) } }"
        );

        var distinctSumSql = Filled.Generated(
            ReadValuesSchema,
            "query q() { from c in Customer select { s = sum(from x in c.notes select distinct length(x)) } }"
        );

        var invalidSelect = Filled.Diagnostics(
            ReadValuesSchema,
            "query q() { from c in Customer select { n = count(from x in c.notes select x.nope) } }"
        );

        await Assert.That(distinctCountSql).Contains("SELECT DISTINCT length(");
        await Assert.That(distinctCountSql).DoesNotContain("SELECT DISTINCT \"$notes\".\"text\"");

        await Assert.That(distinctSumSql).Contains("SELECT DISTINCT length(");
        await Assert.That(distinctSumSql).DoesNotContain("SELECT DISTINCT \"$notes\".\"text\"");

        await Assert.That(invalidSelect).IsNotEmpty();
    }

    [Test]
    public async Task All_with_distinct_and_paging_deduplicates_before_paging()
    {
        var sql = Filled.Generated(
            Schema,
            "query q() { from c in Customer select { ok = all(from o in c.orders order by o.paid skip 1 take 1 select distinct o.paid) } }"
        );

        await Assert.That(sql).Contains("SELECT DISTINCT \"o\".\"paid\" AS \"__v\"");
        await Assert.That(sql).Contains("IS NOT TRUE");
    }

    [Test]
    public async Task Removed_method_suggestion_does_not_rename_function_call_matching_lambda_parameter()
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            "query q() { from c in Customer where (from o in c.orders select o).Any(count => count(count.items) > 0) select c }"
        );

        await Assert
            .That(diagnostics[0])
            .StartsWith("ORM105")
            .And.Contains("any(from o in c.orders where count(o.items) > 0)");
    }

    [Test]
    public async Task Removed_method_suggestion_does_not_rename_qualified_names_after_double_colon()
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            "query q() { from c in Customer where (from o in c.orders select o).Any(tenant => o.code == session.tenant) select c }"
        );

        await Assert
            .That(diagnostics[0])
            .StartsWith("ORM105")
            .And.Contains("any(from o in c.orders where o.code == session.tenant)");
    }

    [Test]
    public async Task Paged_let_collection_inside_aggregate_seals_inner_page_before_outer_skip_or_take()
    {
        var sql = Filled.Generated(
            Schema,
            """
            query q() {
              from c in Customer
              let top2 = (from o in c.orders order by o.total descending take 2 select o)
              select {
                capped = count(from o in top2 take 5)
                second_total = sum(from o in top2 skip 1 select o.total)
              }
            }
            """
        );

        await Assert.That(sql).Contains("LIMIT 2");
        await Assert.That(sql).Contains("LIMIT 5");
        await Assert.That(sql).Contains("OFFSET 1");
    }

    [Test]
    public async Task Layered_aggregate_over_let_selecting_navigated_member_keeps_join_inside_subquery()
    {
        const string NavSchema = """
            module shop;

            entity Seller {
              id: Int @primary;
              name: String;
            }

            entity Customer {
              id: Int @primary;
              parent: Seller?;
              orders: Set<Order>;
              notes: Set<String>(from: Note, value: text);
            }

            entity Order {
              id: Int @primary;
              customer: Customer;
              seller: Seller;
              total: Decimal;
            }

            entity Note {
              id: Int @primary;
              customer: Customer;
              text: String;
            }
            """;

        var navigatedLet = Filled.Diagnostics(
            NavSchema,
            """
            query q() {
              from c in Customer
              let names = (from o in c.orders select o.seller.name)
              let top_names = (from o in c.orders order by o.total descending take 2 select o.seller.name)
              select {
                n = count(from x in names where x == "Ada")
                t = count(from x in top_names where x == "Ada")
              }
            }
            """
        );

        var distinctWithOuterJoinDiagnostics = Filled.Diagnostics(
            NavSchema,
            """
            query q() {
              from c in Customer
              where count(from x in c.notes where x != "") > 0 && (c.parent.name ?? "") == "Ada"
              select c
            }
            """
        );

        var distinctWithOuterJoin = Filled.Generated(
            NavSchema,
            """
            query q() {
              from c in Customer
              where count(from x in c.notes where x != "") > 0 && (c.parent.name ?? "") == "Ada"
              select c
            }
            """
        );

        await Assert.That(navigatedLet).IsEmpty();
        await Assert.That(distinctWithOuterJoinDiagnostics).IsEmpty();
        await Assert.That(distinctWithOuterJoin).Contains("LEFT JOIN \"shop\".\"seller\"");
    }

    [Test]
    public async Task Paged_let_collection_with_select_distinct_seals_inner_page()
    {
        const string Query = """
            query q() {
              from c in Customer
              let top2 = (from o in c.orders order by o.total descending take 2 select o)
              select {
                codes = count(from o in top2 select distinct o.code)
                totals = sum(from o in top2 select distinct o.total)
              }
            }
            """;

        var diagnostics = Filled.Diagnostics(Schema, Query);
        var sql = Filled.Generated(Schema, Query);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(sql).Contains("SELECT DISTINCT");
        await Assert.That(sql).Contains("LIMIT 2");
    }

    [Test]
    public async Task Multi_segment_unknown_member_in_aggregate_reports_ORM011_and_distinct_row_count_reports_no_secondary_error()
    {
        var unknownDeep = Filled.Diagnostics(
            Schema,
            "query q() { from o in Order select { n = count(o.customer.nope) } }"
        );

        var distinctWholeRow = Filled.Diagnostics(
            Schema,
            "query q() { from c in Customer select { n = count(from o in c.orders order by o.total take 2 select distinct o) } }"
        );

        await Assert.That(unknownDeep.Count).IsEqualTo(1);
        await Assert.That(unknownDeep[0]).StartsWith("ORM011").And.Contains("nope");
        await Assert.That(distinctWholeRow.Count).IsEqualTo(1);
        await Assert.That(distinctWholeRow[0]).StartsWith("ORM143");
    }

    [Test]
    public async Task Layered_aggregate_select_distinct_shape_and_projection_use_outer_alias()
    {
        const string Query = """
            query q() {
              from c in Customer
              let paid = (from o in c.orders where o.paid select o)
              select {
                shapes = count(from x in paid select distinct x { id; code })
                projected = count(from x in paid select distinct { x.id; x.code })
              }
            }
            """;

        var diagnostics = Filled.Diagnostics(Schema, Query);
        var sql = Filled.Generated(Schema, Query);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(sql).Contains("SELECT DISTINCT");
    }
}
