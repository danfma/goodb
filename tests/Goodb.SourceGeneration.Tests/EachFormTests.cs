using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 087 (#125): <c>sum(c.orders.each.total)</c>, the short form of an aggregate of one member.</summary>
public sealed class EachFormTests
{
    private const string Schema = """
        module shop

        record Line {
          price: Decimal
          units: Int
        }

        entity Region {
          id: Int @primary
          customers: Set<Customer>
        }

        entity Customer {
          id: Int @primary
          name: String
          region: Region
          tags: Set<String>
          orders: Set<Order>
          lines: List<Line>(table: "customer_lines")
          scores: Set<Int>(from: Score, value: points)
        }

        entity Score {
          id: Int @primary
          customer: Customer
          points: Int
        }

        entity Product {
          id: Int @primary
          price: Decimal
        }

        entity Order {
          id: Int @primary
          customer: Customer
          product: Product
          parts: Set<Part>
          total: Decimal
          code: String?
          quantity: Short
          paid: Bool
        }

        entity Part {
          id: Int @primary
          order: Order
          cost: Decimal
        }
        """;

    // The row of the long form is named as the short one names it, so that the SQL is the same to the letter.
    [Test]
    [Arguments(
        "from c in Customer select { c.id; v = sum(c.orders.each.total) }",
        "from c in Customer select { c.id; v = sum(from each in c.orders select each.total) }"
    )]
    [Arguments(
        "from c in Customer select { c.id; v = average(c.orders.each.quantity) }",
        "from c in Customer select { c.id; v = average(from each in c.orders select each.quantity) }"
    )]
    [Arguments(
        "from c in Customer select { c.id; v = min(c.orders.each.code); w = max(c.orders.each.code) }",
        "from c in Customer select { c.id; v = min(from each in c.orders select each.code); w = max(from each in c.orders select each.code) }"
    )]
    [Arguments(
        "from o in Order select { o.id; v = sum(o.customer.orders.each.total) }",
        "from o in Order select { o.id; v = sum(from each in o.customer.orders select each.total) }"
    )]
    [Arguments(
        "from c in Customer select { c.id; v = max(c.lines.each.price) * 2 }",
        "from c in Customer select { c.id; v = max(from each in c.lines select each.price) * 2 }"
    )]
    [Arguments(
        "from c in Customer let paid = (from o in c.orders where o.paid select o) select { c.id; v = sum(paid.each.total) }",
        "from c in Customer let paid = (from o in c.orders where o.paid select o) select { c.id; v = sum(from each in paid select each.total) }"
    )]
    [Arguments(
        "from c in Customer let v = sum(c.orders.each.total) where v > 1 && max(c.orders.each.total) < 9 order by min(c.orders.each.total), v select { c.id; v }",
        "from c in Customer let v = sum(from each in c.orders select each.total) where v > 1 && max(from each in c.orders select each.total) < 9 order by min(from each in c.orders select each.total), v select { c.id; v }"
    )]
    [Arguments(
        "from p in Product left join o in Order on o.product.id == p.id select { p.id; v = sum(o?.parts.each.cost) }",
        "from p in Product left join o in Order on o.product.id == p.id select { p.id; v = sum(from each in o?.parts select each.cost) }"
    )]
    [Arguments(
        "from o in Order group o by o.customer into g let v = sum(g.each.total) where max(g.each.total) > 1 order by v select { g.customer; v; m = average(g.each.quantity) }",
        "from o in Order group o by o.customer into g let v = sum(from each in g select each.total) where max(from each in g select each.total) > 1 order by v select { g.customer; v; m = average(from each in g select each.quantity) }"
    )]
    [Arguments(
        "from o in Order group { o.total; o.code } by o.customer into g select { g.customer; v = sum(g.each.total); w = min(g.each.code) }",
        "from o in Order group { o.total; o.code } by o.customer into g select { g.customer; v = sum(from each in g select each.total); w = min(from each in g select each.code) }"
    )]
    [Arguments(
        "let paid = (from o in Order where o.paid select o) select sum(paid.each.total)",
        "let paid = (from o in Order where o.paid select o) select sum(from each in paid select each.total)"
    )]
    [Arguments(
        "from r in Region select { r.id; v = sum(from c in r.customers select sum(c.orders.each.total)) }",
        "from r in Region select { r.id; v = sum(from c in r.customers select sum(from each in c.orders select each.total)) }"
    )]
    public async Task The_short_form_has_the_SQL_and_the_types_of_the_long_one(
        string shortForm,
        string longForm
    )
    {
        var shortUnit = $"query q() {{ {shortForm} }}";
        var longUnit = $"query q() {{ {longForm} }}";

        await Assert.That(Filled.Diagnostics(Schema, shortUnit)).IsEmpty();
        await Assert.That(Filled.Diagnostics(Schema, longUnit)).IsEmpty();

        var shortLines = WithoutText(Filled.Generated(Schema, shortUnit));
        var longLines = WithoutText(Filled.Generated(Schema, longUnit));

        await Assert.That(string.Join("\n", shortLines.Except(longLines))).IsEqualTo("");
        await Assert.That(shortLines.SequenceEqual(longLines)).IsTrue();
    }

    [Test]
    [Arguments("sum(c.name.each.total)", "ORM641", "'c.name' is not a collection")]
    [Arguments("sum(c.region.each.id)", "ORM641", "'c.region' is not a collection")]
    [Arguments("sum(c.each.total)", "ORM641", "'c' is not a collection")]
    [Arguments("sum(Order.each.total)", "ORM641", "write 'sum(from x in Order select x.total)'")]
    [Arguments("sum(c.ordrs.each.total)", "ORM011", "ordrs")]
    [Arguments("sum(c.orders.each.totl)", "ORM011", "totl")]
    [Arguments("sum(c.tags.each.size)", "ORM613", "tags")]
    [Arguments("sum(c.orders.each.code)", "ORM611", "String")]
    [Arguments("max(c.orders.each.paid)", "ORM611", "Bool")]
    [Arguments(
        "sum(c.orders.each.product.price)",
        "ORM642",
        "write 'sum(from x in c.orders select x.product.price)'"
    )]
    [Arguments(
        "sum(c.orders.each.total * 2)",
        "ORM642",
        "write 'sum(from x in c.orders select x.total * 2)'"
    )]
    [Arguments(
        "max(c.orders.each.code.Trim())",
        "ORM642",
        "write 'max(from x in c.orders select x.code.Trim())'"
    )]
    [Arguments(
        "sum(c.orders.each.parts.each.cost)",
        "ORM642",
        "write 'sum(from x in c.orders select sum(x.parts.each.cost))'"
    )]
    [Arguments("average(c.orders.each.parts.each.cost)", "ORM642", "no second 'each'")]
    [Arguments(
        "sum(c.orders.each.total + c.lines.each.price)",
        "ORM642",
        "a query for each collection"
    )]
    [Arguments("sum(c.orders?.each.total * 2)", "ORM642", "a query for each collection")]
    // A text of the query is shown as it was written, and what it holds is left alone.
    [Arguments(
        """max(c.orders.each.code ?? "a")""",
        "ORM642",
        """write 'max(from x in c.orders select x.code ?? "a")'"""
    )]
    [Arguments(
        """max(c.orders.each.code ?? "c.orders.each.\"b")""",
        "ORM642",
        """write 'max(from x in c.orders select x.code ?? "c.orders.each.\"b")'"""
    )]
    [Arguments("sum(c.orders.each.parts.each)", "ORM642", "a query for each collection")]
    [Arguments("sum(c.orders.each.parts.each.cost * 2)", "ORM642", "a query for each collection")]
    [Arguments(
        "sum(c.orders.each.parts.each.order.parts.each.cost)",
        "ORM642",
        "a query for each collection"
    )]
    [Arguments("sum(c.tags.each)", "ORM613", "only 'count(…)'")]
    [Arguments("sum(c.tags.each * 2)", "ORM613", "only 'count(…)'")]
    [Arguments("any(c.tags.each)", "ORM613", "only 'count(…)'")]
    [Arguments("count(c.tags.each)", "ORM640", "write 'count(c.tags)'")]
    [Arguments("sum(c.orders.each)", "ORM643", "'sum(c.orders.each.member)'")]
    [Arguments("count(c.orders.each)", "ORM640", "write 'count(c.orders)'")]
    [Arguments("count(c.orders.each.total)", "ORM640", "write 'count(c.orders)'")]
    [Arguments("any(c.orders.each.paid)", "ORM640", "write 'any(c.orders)'")]
    [Arguments("all(c.orders.each.paid)", "ORM640", "write 'all(from x in c.orders select …)'")]
    [Arguments("c.orders.each.total", "ORM640", "'sum(c.orders.each.total)'")]
    [Arguments("c.orders.each.total + 1", "ORM640", "'sum(c.orders.each.total)'")]
    [Arguments("c.orders.each", "ORM640", "'sum(c.orders.each.member)'")]
    [Arguments("sum(c.orders?.each.total)", "ORM142", "left join")]
    [Arguments("sum(c.orders.each?.total)", "ORM142", "left join")]
    public async Task What_the_short_form_does_not_take_is_said_with_what_to_write(
        string value,
        string id,
        string message
    )
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            $"query q() {{ from c in Customer select {{ c.id; v = {value} }} }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains(id);
        await Assert.That(diagnostics[0]).Contains(message);

        // What is shown whole builds as it is written.
        if (
            diagnostics[0].Split("write '") is [_, var shown]
            && shown[..shown.LastIndexOf('\'')] is var instead
            && !instead.Contains('…')
        )
        {
            await Assert
                .That(
                    Filled.Diagnostics(
                        Schema,
                        $"query q() {{ from c in Customer select {{ c.id; v = {instead} }} }}"
                    )
                )
                .IsEmpty();
        }
    }

    private const string LeadingThroughEach = """
        module shop

        entity Holder {
          id: Int @primary
          owner: Owner
          nodes: Set<Node>
        }

        entity Owner {
          id: Int @primary
          link: Node
          each: Set<Item>
        }

        entity Node {
          id: Int @primary
          holder: Holder
          each: Leaf
        }

        entity Leaf {
          id: Int @primary
          points: Int
          tags: Set<String>
        }

        entity Item {
          id: Int @primary
          owner: Owner
        }
        """;

    // 'h.owner.each' leads through members named 'each'.
    [Test]
    [Arguments("sum(h.owner.each.each)", "ORM643", "names no member")]
    [Arguments(
        "sum(h.nodes.each.each.points)",
        "ORM642",
        "write 'sum(from x in h.nodes select x.each.points)'"
    )]
    [Arguments("sum(h.owner.link.each.tags)", "ORM613", "only 'count(…)'")]
    [Arguments(
        "sum(h.nodes.each.each.points * 2)",
        "ORM642",
        "write 'sum(from x in h.nodes select x.each.points * 2)'"
    )]
    public async Task A_member_named_each_is_told_from_the_word(
        string value,
        string id,
        string message
    )
    {
        var diagnostics = Filled.Diagnostics(
            LeadingThroughEach,
            $"query q() {{ from h in Holder select {{ h.id; v = {value} }} }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains(id);
        await Assert.That(diagnostics[0]).Contains(message);
    }

    // Also where the items are those of a group or of a 'let', a member is told from the word.
    [Test]
    [Arguments(
        "from n in Node group n by n.holder into g select { v = sum(g.each.each.points * 2) }",
        "write 'sum(from x in g select x.each.points * 2)'"
    )]
    [Arguments(
        "from h in Holder let n = h.nodes select { h.id; v = sum(n.each.each.points * 2) }",
        "write 'sum(from x in n select x.each.points * 2)'"
    )]
    [Arguments(
        "from h in Holder group h by h.owner into g select { v = sum(g.each.nodes.each.id * 2) }",
        "a query for each collection"
    )]
    public async Task The_items_of_a_group_or_a_let_are_read_the_same(string query, string message)
    {
        var diagnostics = Filled.Diagnostics(LeadingThroughEach, $"query q() {{ {query} }}");

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains("ORM642");
        await Assert.That(diagnostics[0]).Contains(message);
    }

    // The removed form of a call (ORM105) is shown with the same texts.
    [Test]
    [Arguments(
        """c.orders.Count(o => o.code == "a \"b\"")""",
        """'count(from o in c.orders where o.code == "a \"b\"")'"""
    )]
    [Arguments(
        """(from o in c.orders select o).Count(p => p.code == "a")""",
        """'count(from o in c.orders where o.code == "a")'"""
    )]
    public async Task A_removed_call_is_shown_with_its_texts(string value, string replacement)
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            $"query q() {{ from c in Customer select {{ c.id; v = {value} }} }}"
        );

        await Assert.That(diagnostics[0]).Contains("ORM105");
        await Assert.That(diagnostics[0]).Contains(replacement);
    }

    [Test]
    [Arguments("where c.orders.each.total > 1 select c", "ORM640")]
    [Arguments("order by c.orders.each.total select c", "ORM640")]
    [Arguments("let x = 1; select { c.id; v = sum(c.orders.each.product.price) + x }", "ORM642")]
    public async Task The_other_clauses_refuse_it_too(string clauses, string id)
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            $"query q() {{ from c in Customer {clauses} }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains(id);

        // The name of the row that is shown is one that the query does not have.
        await Assert.That(diagnostics[0]).DoesNotContain("select x.product");
    }

    [Test]
    [Arguments("by each = o.customer into g select { n = count(g) }", "ORM644")]
    [Arguments("by o.customer into g select { v = sum(g.each) }", "ORM643")]
    [Arguments("by o.customer into g select { v = sum(g.each.product.price) }", "ORM642")]
    [Arguments("by o.customer into g select { v = count(g.each) }", "ORM640")]
    [Arguments("by o.customer into g select { v = g.each.total }", "ORM640")]
    [Arguments("by o.customer into g select { v = sum(g.customer.each.total) }", "ORM641")]
    [Arguments("by o.customer into g select { v = sum(o.each.total) }", "ORM617")]
    public async Task A_group_refuses_the_same_and_a_key_named_each(string rest, string id)
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            $"query q() {{ from o in Order group o {rest} }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains(id);
    }

    [Test]
    public async Task A_mutation_refuses_it_as_the_long_form()
    {
        const string Short =
            "mutation m() { update Customer c where sum(c.orders.each.total) > 1 set { c.name = \"a\" } }";

        var diagnostics = Filled.Diagnostics(Schema, Short);

        var longForm = Filled.Diagnostics(
            Schema,
            Short.Replace("c.orders.each.total", "from o in c.orders select o.total")
        );

        await Assert.That(diagnostics).IsEquivalentTo(longForm);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains("ORM612");
    }

    [Test]
    public async Task Each_stays_free_as_a_name()
    {
        const string NamedEach = """
            module shop

            entity Owner {
              id: Int @primary
              each: Holder
              name: String
            }

            entity Holder {
              id: Int @primary
              each: Int
              owner: Owner
              items: Set<Item>
              scores: Set<Int>(from: Score, value: points)
            }

            entity Score {
              id: Int @primary
              holder: Holder
              points: Int
            }

            entity Item {
              id: Int @primary
              holder: Holder
              each: Int
            }
            """;

        const string Units = """
            query members(each: Int) {
              from h in Holder
              where h.each == each
              select { h.id; h.each; v = sum(h.items.each.each) + each }
            }

            query aliases() {
              from each in Holder
              where each.each > 1
              select { each.id; v = sum(each.items.each.each) }
            }

            query lets() {
              from h in Holder
              let each = h.items
              select { h.id; v = sum(each.each.each); n = count(each) }
            }

            query values() {
              from o in Owner
              select { o.id; v = sum(o.each.scores); w = max(o.each.items.each.each) }
            }

            query deeper() {
              from h in Holder
              select { h.id; v = sum(h.owner.each.scores) }
            }

            query groups() {
              from i in Item
              group i by i.holder into each
              select { each.holder; v = sum(each.each.each) }
            }

            query each() {
              from h in Holder
              select h
            }
            """;

        await Assert.That(Filled.Diagnostics(NamedEach, Units)).IsEmpty();
    }

    // The documentation of a method and the files that a database is made of show the unit as it is written.
    private static string[] WithoutText(string generated) =>
        [
            .. generated
                .Split('\n')
                .Where(x =>
                    !x.TrimStart().StartsWith("///", System.StringComparison.Ordinal)
                    && !x.TrimStart()
                        .StartsWith("new(\"schema/app.goql\"", System.StringComparison.Ordinal)
                ),
        ];
}
