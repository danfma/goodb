using System.Globalization;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The members that an <c>extension</c> computes of a row (106): of an entity, of a trait and of a view.</summary>
public class RowMemberTests
{
    private const string Schema = """
        module app

        scalar Email extending String

        trait Named { first: String; last: String }

        abstract entity Tracked { added: DateTime }

        entity Sale extending Tracked {
          id: Int @primary
          total: Decimal
          discount: Decimal?
          is_paid: Bool
          day: Date
          due: Date?
          note: String?
          tags: Set<String>
          customer: Customer
          seller: Seller?
          lines: Bag<Line>
        }

        entity Line { id: Int @primary; sale: Sale; price: Decimal; amount: Int }
        entity Customer extending Named { id: Int @primary; mail: Email; city: String? }
        entity Seller extending Named { id: Int @primary; city: String? }

        function new_code(): String = "new_code"

        extension Date { quarter: Int { (this.month + 2) / 3 } }

        extension Sale {
          net: Decimal { this.total - (this.discount ?? 0) }
          net_twice { this.net + this.net }
          twice { this.total + this.total }
          is_open: Bool { !this.is_paid }
          quarter { this.day.quarter }
          label { this.note ?? "none" }
          kind { "sale" }
          code { new_code() }
        }

        extension Line { cost { this.price * this.amount } }
        extension Named { full_name: String { this.first + " " + this.last } initials { this.first + this.last } }
        extension Tracked { is_new { this.added > "2026-01-01T00:00:00Z" } }
        extension Seller { place { this.city ?? "nowhere" } }

        """;

    [Test]
    [Arguments("where s.net > 10 order by s.net select { s.id; s.net }")]
    [Arguments("where s.is_open order by s.net_twice descending select s")]
    [Arguments("select { s.id; s.customer.full_name; s.quarter; s.is_new }")]
    [Arguments("select { s.id; n = s.seller.full_name; p = s.seller.place; s.seller.city }")]
    [Arguments("order by s.kind select { s.id; s.label; s.kind; s.code }")]
    [Arguments(
        "select s { id; net; customer: { full_name }; seller: { place; full_name }; lines: { id; cost } }"
    )]
    [Arguments("left join c in Seller on c.id == s.id select { s.id; c?.full_name; c?.place }")]
    [Arguments("select { s.id; c = sum(from l in s.lines select l.cost) }")]
    [Arguments(
        "group s by s.quarter into g select { g.quarter; n = sum(from x in g select x.net); c = count(g) }"
    )]
    [Arguments("let n = s.net where n > 1 select { s.id; n; t = n + s.net }")]
    [Arguments("where length(s.kind) > 1 && s.label is not null select { s.id }")]
    public async Task It_is_read_wherever_a_query_computes(string clauses)
    {
        await Assert.That(Reported(Query(clauses))).IsEmpty();
    }

    [Test]
    public async Task The_body_is_written_where_the_member_is_read()
    {
        var sql = Sql("where s.net > 10 order by s.net select { s.id; s.quarter }");

        await Assert
            .That(sql)
            .Contains("(CAST(extract(month FROM \"s\".\"day\") AS integer) + 2) / 3 FROM");

        await Assert
            .That(sql)
            .Contains(
                "WHERE (\"s\".\"total\" - (COALESCE(\"s\".\"discount\", '0'::numeric))) > $1"
            );

        await Assert
            .That(sql)
            .Contains(
                "ORDER BY \"s\".\"total\" - (COALESCE(\"s\".\"discount\", '0'::numeric)) ASC"
            );
    }

    [Test]
    public async Task A_reference_is_joined_as_for_a_member_that_it_holds()
    {
        var sql = Sql("select { s.id; n = s.seller.full_name; p = s.seller.place }");

        // A name of a missing seller is missing by itself; a place that is never missing asks for the row.
        await Assert
            .That(sql)
            .Contains(
                "SELECT \"s\".\"id\", \"seller\".\"first\" || ' '::text || \"seller\".\"last\","
                    + " CASE WHEN \"seller\".\"id\" IS NOT NULL THEN COALESCE(\"seller\".\"city\", 'nowhere'::text) END"
                    + " FROM \"app\".\"sale\" \"s\" LEFT JOIN \"app\".\"seller\" \"seller\""
            );
    }

    [Test]
    public async Task The_row_itself_has_no_more_columns()
    {
        var sql = Sql("where s.is_open select s");

        await Assert
            .That(sql)
            .Contains(
                "\"s\".\"seller_id\" FROM \"app\".\"sale\" \"s\" WHERE NOT \"s\".\"is_paid\""
            );
    }

    [Test]
    [Arguments("extension Sale { net { 1 } }", 2)]
    [Arguments("extension Sale { a { 1 } a { 2 } }", 2)]
    [Arguments("extension Sale { total { 1 } }", 2)]
    [Arguments("extension Sale { customer { 1 } }", 2)]
    [Arguments("extension Sale { lines { 1 } }", 2)]
    [Arguments("extension Sale { added { 1 } }", 2)]
    [Arguments("extension Tracked { net { 1 } }", 2)]
    [Arguments("extension Named { city { 1 } }", 3)]
    [Arguments("extension Customer { full_name { 1 } }", 2)]
    [Arguments("extension Sale { length { 1 } upper { this.note } }", 0)]
    [Arguments("extension Line { net { 1 } }", 0)]
    public async Task A_name_that_is_taken_is_told_at_each_place(string text, int times)
    {
        await Assert
            .That(Reported(text))
            .IsEquivalentTo(Enumerable.Repeat("ORM371", times).ToArray());
    }

    [Test]
    [Arguments("where {0} > 10 select s {{ id }}", "s.twice", "(s.total + s.total)")]
    [Arguments("select s {{ id; n = {0} }}", "s.twice", "s.total + s.total")]
    [Arguments("select {{ n = {0} }}", "s.seller.initials", "s.seller.first + s.seller.last")]
    [Arguments(
        "order by {0} select {{ s.id }}",
        "s.customer.initials",
        "s.customer.first + s.customer.last"
    )]
    [Arguments("let n = {0} where n == 2 select {{ n }}", "s.quarter", "s.day.quarter")]
    public async Task The_unit_is_that_of_the_body_written_by_hand(
        string clauses,
        string member,
        string body
    )
    {
        var read = Units(Query(string.Format(CultureInfo.InvariantCulture, clauses, member)));
        var byHand = Units(Query(string.Format(CultureInfo.InvariantCulture, clauses, body)));

        await Assert.That(read).IsEqualTo(byHand);
        await Assert.That(read).Contains("SELECT");
    }

    [Test]
    public async Task Nothing_but_the_units_that_read_it_knows_of_it()
    {
        const string schema = """
            module app
            trait Named { first: String }
            entity Sale extending Named { id: Int @primary; total: Decimal }
            view Dear { from s in Sale where s.total > 1 select { s.id; s.total } }
            query q() { from s in Sale select s }
            mutation m(id: Int) { update Sale s where s.id == id set { s.total = 1 } returning s }

            """;

        const string extensions = """
            extension Sale { net { this.total } }
            extension Named { initial { this.first } }
            extension Dear { half { this.total / 2 } }
            """;

        var without = GeneratedOutput.Sources(GeneratedOutput.Run(schema));

        await Assert
            .That(GeneratedOutput.Sources(GeneratedOutput.Run(schema + extensions)))
            .IsEqualTo(without);
    }

    [Test]
    [Arguments("this", "ORM700")]
    [Arguments("this.customer", "ORM342")]
    [Arguments("this.customer.city", "ORM700")]
    [Arguments("this.customer.full_name", "ORM700")]
    [Arguments("this.lines", "ORM700")]
    [Arguments("count(this.lines)", "ORM700")]
    [Arguments("this.tags", "ORM700")]
    [Arguments("\"a\" in this.tags", "ORM700")]
    [Arguments("count(from s in Sale)", "ORM700")]
    [Arguments("this.nothing", "ORM011")]
    [Arguments("from s in Sale select s", "ORM700")]
    public async Task A_body_reads_only_what_the_row_holds(string body, string code)
    {
        await Assert
            .That(Reported($"extension Sale {{ bad {{ {body} }} }}"))
            .IsEquivalentTo([code]);
    }

    [Test]
    public async Task Members_that_read_one_another_are_refused_and_those_of_what_is_extended_are_read()
    {
        await Assert
            .That(Reported("extension Sale { one { this.two } two { this.one } }"))
            .IsEquivalentTo(["ORM701"]);

        await Assert
            .That(Reported("extension Customer { greeting { \"Hi \" + this.full_name } }"))
            .IsEmpty();

        await Assert
            .That(Reported("extension Named { bad { this.id } }"))
            .IsEquivalentTo(["ORM011"]);
    }

    // Each in both orders of declaration, and read from either side: what is judged first changes nothing.
    [Test]
    [Arguments("from a in A select { a.x }", "x { this.b.y }", "y { this.a.x }", "ORM701")]
    [Arguments("from b in B select { b.y }", "x { this.b.y }", "y { this.a.x }", "ORM701")]
    [Arguments(
        "from b in B select { b.y }",
        "x { this.b.w } z { this.id }",
        "y { this.a.z } w { this.id }",
        ""
    )]
    [Arguments(
        "from a in A select { a.x }",
        "x { this.b.w } z { this.id }",
        "y { this.a.z } w { this.id }",
        ""
    )]
    [Arguments(
        "from a in A select { a.x }",
        "x { this.b.y } z { this.id }",
        "y { this.a.z }",
        "ORM700"
    )]
    [Arguments(
        "from b in B select { b.y }",
        "x { this.b.y } z { this.id }",
        "y { this.a.z }",
        "ORM700"
    )]
    public async Task Entities_whose_members_read_one_another_are_judged_as_one(
        string query,
        string ofA,
        string ofB,
        string code
    )
    {
        var extensions = new[] { $"extension A {{ {ofA} }}", $"extension B {{ {ofB} }}" };
        var expected = code.Length == 0 ? Array.Empty<string>() : [code];

        foreach (var ordered in new[] { extensions, [.. extensions.Reverse()] })
        {
            var run = GeneratedOutput.Run(
                $$"""
                module app
                entity A { id: Int @primary; b: B? }
                entity B { id: Int @primary; a: A? }
                {{string.Join("\n", ordered)}}
                query q() { {{query}} }
                """
            );

            await Assert.That(GeneratedOutput.Ids(run)).IsEquivalentTo(expected);

            if (code.Length == 0)
            {
                await Assert
                    .That(SqlOf(run))
                    .Contains(
                        query.Contains("a.x")
                            ? "\"b_id\" FROM \"app\".\"a\""
                            : "\"a_id\" FROM \"app\".\"b\""
                    );
            }
        }
    }

    [Test]
    public async Task A_circle_over_three_entities_is_told_once()
    {
        const string text = """
            module app
            entity A { id: Int @primary; b: B? }
            entity B { id: Int @primary; c: C? }
            entity C { id: Int @primary; a: A? }
            extension A { x { this.b.y } }
            extension B { y { this.c.z } }
            extension C { z { this.a.x } }

            """;

        foreach (var read in new[] { "A select { r.x }", "B select { r.y }", "C select { r.z }" })
        {
            await Assert
                .That(
                    GeneratedOutput.Ids(
                        GeneratedOutput.Run(text + $"query q() {{ from r in {read} }}")
                    )
                )
                .IsEquivalentTo(["ORM701"]);
        }
    }

    // The type of what is read decides how the body is read, so it has to be known first.
    [Test]
    [Arguments("this.content[\"title\"] as String")]
    [Arguments("this.content[\"title\"] as String + \"!\"")]
    [Arguments("(this.content ?? this.content)[\"title\"] as String")]
    public async Task A_document_that_a_trait_computes_is_read_whatever_is_declared_first(
        string body
    )
    {
        var extensions = new[]
        {
            $"extension Page {{ title {{ {body} }} }}",
            "extension Document { content { this.data } }",
        };

        foreach (var ordered in new[] { extensions, [.. extensions.Reverse()] })
        {
            var run = GeneratedOutput.Run(
                $$"""
                module app
                trait Document { data: Json? }
                entity Page extending Document { id: Int @primary }
                {{string.Join("\n", ordered)}}
                query q() { from p in Page select { p.title } }
                """
            );

            await Assert.That(GeneratedOutput.Ids(run)).IsEmpty();
            await Assert.That(SqlOf(run)).Contains("title");
        }
    }

    // The query of a view is judged before the view has members, and so are the members that it reads.
    [Test]
    public async Task Members_of_a_view_are_judged_once_it_has_its_own()
    {
        const string text = """
            view Dear { from s in Sale where s.total > 1 select { s.id; s.total } }
            view Wrong { from s in Sale where s.is_open select { s.id } }
            extension Dear { half { this.total / 2 } bad { this.nothing } }
            query q() { from d in Dear select { d.half } }
            """;

        await Assert.That(Reported(text)).IsEquivalentTo(["ORM374", "ORM011"]);
    }

    [Test]
    [Arguments("update Sale s where s.id == id set { s.net = 1 }")]
    [Arguments("update Sale s where s.id == id set { s.net += 1 }")]
    [Arguments("update Sale s where s.id == id set { s.total = 1 } returning s.net")]
    [Arguments("update Sale s where s.id == id set { s.total = 1 } returning { s.id; s.net }")]
    [Arguments("insert Line l { l.id = id; l.price = 2; l.amount = 1; l.sale.id = 3; l.cost = 2 }")]
    [Arguments(
        "insert Line l matched by l.id { l.id = id; l.price = 2; l.amount = 1; l.sale.id = 3 } else update { l.cost = 1 }"
    )]
    public async Task It_is_not_written_and_no_returning_gives_it(string command)
    {
        await Assert
            .That(Reported($"mutation m(id: Int) {{ {command} }}"))
            .IsEquivalentTo(["ORM374"]);
    }

    [Test]
    [Arguments("x: Int @check(y > 1)")]
    [Arguments("x: Int; rules { check(y > 1) }")]
    [Arguments("x: Int; rules { index(y) }")]
    [Arguments("x: Int; rules { unique(x, y) }")]
    [Arguments("x: Int; z: Int; rules { unique(x, z, where: y > 1) }")]
    [Arguments("x: Int; rules { postgres::policy(y == session.who) }")]
    public async Task No_rule_of_the_entity_reads_it(string members)
    {
        var text = $"session who: Int\nentity Held {{ id: Int @primary; {members} }}\n";

        await Assert
            .That(Reported(text + "extension Held { y { this.x } }"))
            .IsEquivalentTo(["ORM374"]);

        await Assert
            .That(Reported(text + "extension Sale { y { this.total } }"))
            .IsEquivalentTo(["ORM031"]);
    }

    [Test]
    [Arguments("select { o.id; o.net }")]
    [Arguments("where o.is_open select { o.id }")]
    [Arguments("select { o.id; n = o.net_twice }")]
    public async Task A_view_reads_none(string clauses)
    {
        await Assert
            .That(Reported($"view Open {{ from o in Sale {clauses} }}"))
            .IsEquivalentTo(["ORM374"]);
    }

    [Test]
    public async Task Each_query_of_several_may_list_it()
    {
        await Assert
            .That(
                Reported(
                    "query q() { from x in (from s in Sale select { s.id; s.net }) also (from s in Sale select { s.id; s.net }) select { id = x.id; net = x.net } }"
                )
            )
            .IsEmpty();
    }

    [Test]
    [Arguments("where any(from l in s.lines select { l.cost }) select { s.id }")]
    [Arguments("select { s.id; n = count(from l in s.lines select { l.id; l.cost }) }")]
    [Arguments("select { s.id; n = count(from l in s.lines select distinct { l.cost }) }")]
    [Arguments(
        "group s by s.is_paid into g select { g.is_paid; n = count(from x in g select { x.net }) }"
    )]
    [Arguments("select { s.id; costs = (from l in s.lines select { l.id; l.cost }) }")]
    [Arguments("select s { id; costs = (from l in s.lines select { l.id; l.cost }) }")]
    public async Task Rows_that_are_counted_may_list_it(string clauses)
    {
        await Assert.That(Reported(Query(clauses))).IsEmpty();
    }

    // What calls '@pure' functions alone is written in each place (111), as its body written by hand is.
    [Test]
    [Arguments("s.sized", "size(s.id)")]
    [Arguments("s.sized_again", "size(s.id) + size(s.id)")]
    [Arguments("s.customer.sized_name", "size(s.customer.id)")]
    public async Task Rows_that_are_read_twice_are_written_twice_where_it_calls_pure_functions(
        string member,
        string body
    )
    {
        var read = Units(ReadTwice("@pure", member));

        await Assert.That(read).Contains("\"abs\"(");
        await Assert.That(read).DoesNotContain("MATERIALIZED");
        await Assert.That(read).IsEqualTo(Units(ReadTwice("@pure", body)));
    }

    [Test]
    [Arguments("s.sized")]
    [Arguments("s.sized_again")]
    [Arguments("s.customer.sized_name")]
    public async Task Rows_that_are_read_twice_are_held_where_it_calls_another_function(
        string member
    )
    {
        await Assert.That(Units(ReadTwice("", member))).Contains("AS MATERIALIZED");
    }

    [Test]
    [Arguments("select { s.id; s.sized }")]
    [Arguments("select s { id; sized }")]
    [Arguments("select { s.id; s.sized_again }")]
    public async Task Rows_that_name_it_in_their_list_are_held_as_well(string select)
    {
        var units = ReadTwice("", "1").Replace("select { s.id; m = 1 }", select);

        await Assert.That(Units(units)).Contains("AS MATERIALIZED");
        await Assert.That(Units("@pure " + units.TrimStart())).DoesNotContain("MATERIALIZED");
    }

    private static string ReadTwice(string annotation, string value) =>
        $$"""
            {{annotation}} function size(value: Int): Int = "abs"
            extension Sale { sized { size(this.id) } sized_again { this.sized + this.sized } }
            extension Customer { sized_name { size(this.id) } }

            query q() {
              let rows = (from s in Sale select { s.id; m = {{value}} })
              from e in rows also rows
              select e
            }
            """;

    private static string Units(string query) =>
        string.Join(
            "\n",
            GeneratedOutput
                .Run(Schema + query)
                .Results.Single()
                .GeneratedSources.Where(x => x.HintName.Contains("Queries"))
                .Select(x => x.SourceText.ToString())
        );

    private static IReadOnlyList<string> Reported(string text) =>
        GeneratedOutput.Ids(GeneratedOutput.Run(Schema + text));

    private static string Query(string clauses) => $"query q() {{ from s in Sale {clauses} }}";

    private static string Sql(string clauses) =>
        SqlOf(GeneratedOutput.Run(Schema + Query(clauses)));

    private static string SqlOf(Microsoft.CodeAnalysis.GeneratorDriverRunResult run) =>
        string.Join(
                "\n",
                run.Results.Single()
                    .GeneratedSources.Where(x =>
                        x.HintName.Contains("Queries")
                        && x.HintName.EndsWith("PostgreSql.g.cs", StringComparison.Ordinal)
                    )
                    .Select(x => x.SourceText.ToString())
            )
            .Replace("\\\"", "\"")
            .Replace("\"\"", "\"");
}
