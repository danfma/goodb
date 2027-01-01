using System.Linq;
using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 103: a function with a body is written in GoodbQL, and the build writes it where it is called.</summary>
public sealed class WrittenFunctionTests
{
    private const string Schema = """
        module app

        session tenant: Uuid

        entity Order {
          id: Int @primary
          total: Decimal
          discount: Decimal?
          rate: Decimal
          count: Int
          name: String
          note: String?
          at: DateTime
          customer: Customer
        }

        entity Customer { id: Int @primary; name: String }

        entity Ware { id: Int @primary; language: String; titles: Map<String, WareTitle>(key: locale) }

        entity WareTitle {
          id: Int @primary
          ware: Ware
          locale: String
          text: String

          rules { unique(ware, locale) }
        }

        function new_id(): Uuid = postgres::"gen_random_uuid", sqlite::"new_id"
        function lower(value: String): String = "lower"

        function net(total: Decimal, discount: Decimal?) {
          total - (discount ?? 0)
        }

        function net_with_tax(total: Decimal, discount: Decimal?, rate: Decimal): Decimal {
          let base = net(total, discount)
          base + base * rate
        }

        function pair(value: Uuid) { value == value }
        function twice(value: Int): Int { value + value }
        function first(value: Int, other: Uuid) { value }

        """;

    private const string Root = "function root(value: Int): Double = \"sqrt\"\n";
    private const string Kept = "function kept(value: Bool, other: Bool) { value }\n";

    [Test]
    public async Task The_body_is_written_where_it_is_called()
    {
        await Assert
            .That(Sql("select { o.id; net = net(o.total, o.discount) }"))
            .Contains("\"o\".\"total\" - (COALESCE(\"o\".\"discount\",");
    }

    [Test]
    [Arguments("select { o.id; v = net(o.total, o.discount) * 2 }")]
    [Arguments("where net(o.total, o.discount) > 10 select o")]
    [Arguments("order by net(o.total, o.discount) select o")]
    [Arguments("let n = net(o.total, o.discount) where n > 1 select { o.id; n }")]
    [Arguments("select { v = app.net_with_tax(o.total, o.discount, o.rate) }")]
    [Arguments("select { v = twice(o.count - 1) }")]
    [Arguments("select { v = first(o.count, new_id()) }")]
    [Arguments("join c in Customer on c.id == twice(o.count) select { o.id; c.name }")]
    public async Task It_is_called_where_a_function_of_the_database_is(string clauses)
    {
        await Assert.That(Reported($"query q() {{ from o in Order {clauses} }}")).IsEmpty();
    }

    [Test]
    public async Task It_is_called_in_a_mutation()
    {
        await Assert
            .That(
                Reported(
                    "mutation m(id: Int) { update Order o where o.id == id set { o.total = net(o.total, o.discount) } }"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task What_it_is_given_keeps_its_own_parentheses()
    {
        await Assert.That(Sql("select { v = twice(o.count - 1) }")).Contains(") + (");
        await Assert
            .That(Sql("select { v = net(o.total, o.discount) * 2 }"))
            .Contains("(\"o\".\"total\" - ");
    }

    [Test]
    public async Task What_may_change_is_computed_once()
    {
        var sql = Sql("select { o.id; same = pair(new_id()) }");

        await Assert.That(Count(sql, "gen_random_uuid")).IsEqualTo(1);
        await Assert.That(sql).Contains("IS NULL OR TRUE) OFFSET 0");
    }

    [Test]
    public async Task A_let_that_is_given_to_what_reads_it_twice_is_computed_once()
    {
        var sql = Sql("let made = new_id() select { o.id; same = pair(made) }");

        await Assert.That(Count(sql, "gen_random_uuid")).IsEqualTo(1);
    }

    [Test]
    [Arguments("where pair(new_id()) == (o.id > 1) select o", "gen_random_uuid", 1)]
    [Arguments(
        "let made = new_id() where pair(made) == (o.id > 1) select { o.id; made }",
        "gen_random_uuid",
        1
    )]
    [Arguments("where joined(lower(o.customer.name)) != \"x\" select o", "\"lower\"", 1)]
    [Arguments("order by joined(lower(o.customer.name)), o.id take 2 select o", "\"lower\"", 1)]
    [Arguments("select { o.id; v = joined(lower(o.customer.name)) }", "\"lower\"", 1)]
    [Arguments(
        "order by o.id take 2 where o.id > 0 select { o.id; v = joined(lower(o.name)) }",
        "\"lower\"",
        1
    )]
    [Arguments(
        "let made = new_id() select { o.id; made; again = given(made) }",
        "gen_random_uuid",
        1
    )]
    [Arguments(
        "select { o.id; v = joined(lower(o.name)); w = joined(lower(o.name)) }",
        "\"lower\"",
        2
    )]
    [Arguments(
        "select { o.id; v = twice(count(from c in Customer where c.id > o.id select c)) }",
        "count(*)",
        1
    )]
    [Arguments("select { o.id; v = (joined(lower(o.name)) ?? \"a\") + \"b\" }", "\"lower\"", 1)]
    [Arguments("select { o.id; v = 1 + twice(length(o.name)) * 2 }", "\"length\"", 1)]
    [Arguments("where twice(length(o.name)) == 4 select o", "\"length\"", 1)]
    [Arguments("where o.name == joined(lower(o.name)) select o", "\"lower\"", 1)]
    // What is checked and not read leaves nothing of itself, as deep as it is.
    [Arguments("select { v = first(o.count, new_id()) }", "gen_random_uuid", 0)]
    [Arguments("select { v = first_of(o.count, pair(new_id())) }", "gen_random_uuid", 0)]
    [Arguments("where first_of(o.count, pair(new_id())) > 1 select o", "gen_random_uuid", 0)]
    [Arguments("select { v = named(o.name, joined(lower(\"x\"))) }", "\"lower\"", 0)]
    [Arguments("let unused = joined(lower(\"x\")) select { o.id }", "\"lower\"", 0)]
    [Arguments("let unused = pair(new_id()) select { o.id }", "gen_random_uuid", 0)]
    [Arguments("let x = pair(new_id()) select { v = first_of(o.count, x) }", "gen_random_uuid", 0)]
    [Arguments(
        "let m = new_id() select { a = first(o.count, m); b = first(o.count, m) }",
        "gen_random_uuid",
        0
    )]
    [Arguments("let m = lower(\"x\") select { v = named(o.name, m) }", "\"lower\"", 0)]
    [Arguments(
        "let m = lower(\"x\"); let n = joined(m) select { v = named(o.name, n) }",
        "\"lower\"",
        0
    )]
    [Arguments(
        "let m = new_id() select { a = first(o.count, m); b = first_of(o.count, pair(m)) }",
        "gen_random_uuid",
        0
    )]
    [Arguments("let m = new_id() select { a = first(o.count, m); m }", "gen_random_uuid", 1)]
    [Arguments(
        "let m = new_id() where first(o.count, m) > 1 select { o.id }",
        "gen_random_uuid",
        0
    )]
    [Arguments(
        "let c = (from x in Customer where x.id > o.id select x) select { v = first_of(o.count, count(c) > 1) }",
        "count(*)",
        0
    )]
    [Arguments(
        "group o by o.name into g let n = count(g) select { name = g.name; v = first_of(1, n > 1) }",
        "count(*)",
        0
    )]
    [Arguments(
        "select { v = count(from c in Customer let m = new_id() where first(c.id, m) > o.id select c) }",
        "gen_random_uuid",
        0
    )]
    public async Task What_may_change_is_written_once_or_not_at_all(
        string clauses,
        string called,
        int times
    )
    {
        const string functions = """
            function length(text: String): Int = "length"
            function joined(text: String) { text + text }
            function given(value: Uuid) { value == value ? value : value }
            function first_of(value: Int, other: Bool) { value }
            function named(value: String, other: String) { value }

            """;

        var result = GeneratedOutput.Run(
            Schema + functions + $"query q() {{ from o in Order {clauses} }}"
        );

        await Assert.That(result.Results.Single().Exception?.ToString()).IsNull();
        await Assert.That(GeneratedOutput.Ids(result)).IsEmpty();
        await Assert.That(Count(Sql(result), called)).IsEqualTo(times);
    }

    [Test]
    [Arguments(
        "select { a = joined(lower(w.titles[\"en\"]?.text ?? \"\")); b = named(w.language, joined(lower(w.titles[\"en\"]?.text ?? \"\"))) }",
        1
    )]
    [Arguments(
        "let t = w.titles[\"en\"] select { a = joined(lower(t?.text ?? \"\")); b = named(w.language, joined(lower(t?.text ?? \"\"))) }",
        1
    )]
    [Arguments(
        "let t = w.titles[\"en\"] select { b = named(w.language, joined(lower(t?.text ?? \"\"))) }",
        0
    )]
    public async Task What_is_not_read_takes_no_join_from_what_is(string clauses, int joins)
    {
        const string functions = """
            function joined(text: String) { text + text }
            function named(value: String, other: String) { value }

            """;

        var result = GeneratedOutput.Run(
            Schema + functions + $"query q() {{ from w in Ware {clauses} }}"
        );

        await Assert.That(GeneratedOutput.Messages(result)).IsEmpty();
        await Assert.That(Count(Sql(result), "LEFT JOIN")).IsEqualTo(joins);
    }

    [Test]
    [Arguments("let m = o.name select { v = twice(first(o.count, m)) }", "ORM373")]
    [Arguments("let m = o.name; let n = m select { v = first(o.count, n) }", "ORM373")]
    [Arguments("let m = o.nothing select { v = first(o.count, m) }", "ORM011")]
    [Arguments("let c = o.nothing; let m = c select { v = first(o.count, m) }", "ORM011")]
    [Arguments("select { v = o.count > 1 && first_bool(true, pair(new_id())) }", "ORM703")]
    public async Task What_is_not_read_is_checked_and_told_once(string clauses, string code)
    {
        const string function = "function first_bool(value: Bool, other: Bool) { value }\n";

        await Assert
            .That(Reported(function + $"query q() {{ from o in Order {clauses} }}"))
            .IsEquivalentTo([code]);
    }

    // A 'let' that is read once is the way to do it (FR-012), however often what is not read names it.
    [Test]
    [Arguments("let m = new_id() where o.count > 1 && kept(o.id > 1, pair(m)) select { o.id; m }")]
    [Arguments(
        "let m = new_id() where o.count > 1 ? kept(o.id > 1, pair(m)) : false select { o.id; m }"
    )]
    [Arguments(
        "let m = new_id() where count(from c in Customer where kept(c.id > 1, pair(m)) select c) > o.count select { o.id; m }"
    )]
    [Arguments(
        "let m = new_id() join c in Customer on c.id == o.count && kept(o.id > 1, pair(m)) select { o.id; m }"
    )]
    [Arguments(
        "let m = new_id() order by o.id pick 1 per kept(o.id > 1, pair(m)) select { o.id; m }"
    )]
    [Arguments(
        "let m = new_id() where o.count > least && kept(o.id > 1, pair(m)) when least select { o.id; m }"
    )]
    [Arguments(
        "let m = new_id(); let n = o.count > 1 && kept(o.id > 1, pair(m)) select { o.id; m; n }"
    )]
    [Arguments("let m = new_id(); let n = o.count > 1 && pair(m) select { o.id; m }")]
    [Arguments(
        "let m = new_id(); let n = o.count > 1 && pair(m) select { o.id; m; v = kept(o.id > 1, n) }"
    )]
    [Arguments(
        "let m = new_id(); let c = (from x in Customer where kept(x.id > 1, pair(m)) select x) select { o.id; m; n = count(c) }"
    )]
    [Arguments(
        "let m = new_id() select { o.id; m; c = (from x in Customer where kept(x.id > 1, pair(m)) select { x.id }) }"
    )]
    [Arguments(
        "group o by o.name into g order by g.name take 2 let m = new_id() where g.name == \"a\" && kept(g.name != \"b\", pair(m)) select { g.name; m }"
    )]
    [Arguments(
        "group o by o.name into g let m = new_id() order by g.name take 2 where g.name == \"a\" && kept(g.name != \"b\", pair(m)) select { g.name; m }"
    )]
    public async Task What_is_not_read_takes_nothing_from_a_let_that_is_read_once(string clauses)
    {
        var result = GeneratedOutput.Run(
            Schema + Kept + $"query q(least: Int?) {{ from o in Order {clauses} }}"
        );

        await Assert.That(GeneratedOutput.Messages(result)).IsEmpty();
        await Assert.That(Count(Sql(result), "gen_random_uuid")).IsEqualTo(1);
    }

    [Test]
    [Arguments(
        "join c in Customer on c.id == o.count order by o.id take 2 where {0}(c.name == \"a\", missing(joined(lower(c.name)))) select { o.id; c.name }",
        true
    )]
    [Arguments(
        "join c in Customer on c.id == o.count order by o.id take 2 order by {0}(c.name == \"a\", missing(joined(lower(c.name)))) select { o.id; c.name }",
        true
    )]
    [Arguments(
        "let m = lower(o.name) order by o.id take 2 where {0}(o.id > 1, missing(joined(lower(m)))) select { o.id; m; n = m }",
        true
    )]
    [Arguments(
        "let m = lower(o.name) order by o.id take 2 where {0}(o.id > 1, missing(joined(lower(m)))) select { o.id }",
        true
    )]
    [Arguments(
        "let m = o.customer.name order by o.id take 2 where {0}(o.id > 1, missing(joined(lower(m)))) select { o.id }",
        true
    )]
    [Arguments(
        "group o by o.name into g let m = new_id() select { g.name; v = {0}(g.name == \"a\", pair(m)) }",
        true
    )]
    [Arguments("select { o.id; v = o.count > 1 && {0}(true, pair(new_id())) }", true)]
    [Arguments(
        "join c in Customer on c.id == o.count where {0}(c.name == \"a\", missing(joined(lower(c.name)))) select { o.id }",
        false
    )]
    [Arguments(
        "let m = o.customer.name where {0}(o.id > 1, missing(joined(lower(m)))) select { o.id }",
        false
    )]
    [Arguments(
        "let m = lower(o.name); let n = m where o.count > 1 && {0}(o.id > 1, missing(joined(n))) select { o.id; n }",
        false
    )]
    [Arguments(
        "let m = lower(o.name) order by o.id take 2 where {0}(o.id > 1, missing(joined(m))) select { o.id }",
        false
    )]
    public async Task What_is_not_read_is_refused_where_what_is_read_is(
        string clauses,
        bool isRefused
    )
    {
        const string functions = """
            function joined(text: String) { text + text }
            function missing(value: String?) { value is null }
            function all_of(value: Bool, other: Bool) { value && other }

            """;

        string[] expected = isRefused ? ["ORM703"] : [];

        foreach (var function in new[] { "all_of", "kept" })
        {
            var unit = $"query q() {{ from o in Order {clauses.Replace("{0}", function)} }}";

            await Assert.That(Reported(functions + Kept + unit)).IsEquivalentTo(expected);
        }
    }

    [Test]
    [Arguments("let c = (from x in Customer where x.nothing == 1 select x)")]
    [Arguments("let c = (from x in Customer where x.name == 1 select x)")]
    public async Task A_collection_that_is_not_read_is_told_once(string let)
    {
        const string functions = "function joined(text: String) { text + text }\n";
        var unit =
            $"query q() {{ from o in Order {let} select {{ v = kept(true, count(c) > 1) }} }}";

        await Assert.That(Reported(functions + Kept + unit).Length).IsEqualTo(1);
    }

    // PostgreSQL computes a value that names nothing of a row once for all of them.
    [Test]
    [Arguments(
        "let m = new_id() select { o.id; m; again = m }",
        "WHERE (\"o\".\"id\" IS NULL OR TRUE)"
    )]
    [Arguments(
        "join c in Customer on c.id == o.count let m = new_id() select { o.id; m; again = m }",
        "WHERE (\"o\".\"id\" IS NULL OR \"c\".\"id\" IS NULL OR TRUE)"
    )]
    [Arguments(
        "join c in Customer on c.id == o.count order by o.id take 2 let m = new_id() select { o.id; m; again = m }",
        "WHERE (\"o\".\"id\" IS NULL OR \"o\".\"c.id\" IS NULL OR TRUE)"
    )]
    [Arguments(
        "group o by o.name, o.count into g order by g.name take 2 let m = new_id() select { g.name; m; again = m }",
        "WHERE (\"o\".\"name\" IS NULL OR \"o\".\"count\" IS NULL OR TRUE)"
    )]
    [Arguments(
        "select { o.id; c = (from x in Customer let m = new_id() select { x.id; m; again = m }) }",
        "WHERE (\"x\".\"id\" IS NULL OR TRUE) AND num_nulls(\"o\".\"id\") >= 0 OFFSET 0"
    )]
    [Arguments(
        "select { o.id; c = (from x in Customer where x.id == o.id let m = new_id() select { x.id; m; again = m }) }",
        "AND num_nulls(\"o\".\"id\") >= 0 OFFSET 0"
    )]
    [Arguments(
        "join c in Customer on c.id == o.count select { o.id; n = count(from x in Ware let m = new_id() where pair(m) == (x.id > 0) select x) }",
        "AND num_nulls(\"o\".\"id\") >= 0 AND num_nulls(\"c\".\"id\") >= 0 OFFSET 0"
    )]
    [Arguments(
        "group o by o.name, o.count into g select { g.name; c = (from x in Customer let m = new_id() select { x.id; m; again = m }) }",
        "AND num_nulls(\"o\".\"name\") >= 0 AND num_nulls(\"o\".\"count\") >= 0 OFFSET 0"
    )]
    public async Task A_let_that_calls_the_database_is_one_of_each_row(string clauses, string tie)
    {
        await Assert.That(Sql(clauses)).Contains(tie);
    }

    [Test]
    [Arguments("let m = o.count + 1 select { o.id; m; again = m }")]
    [Arguments("let m = lower(o.name) select { o.id; m; again = m }")]
    [Arguments("let m = now() select { o.id; m; again = m }")]
    [Arguments("let m = count(from c in Customer select c) select { o.id; m; again = m }")]
    public async Task A_let_that_is_the_same_for_every_row_keeps_its_sql(string clauses)
    {
        await Assert.That(Sql(clauses)).DoesNotContain("OR TRUE");
    }

    // The value itself says already of which outer row it is, or is the same for all.
    [Test]
    [Arguments("let m = now() select { x.id; m; again = m }")]
    [Arguments("let m = x.name + \"!\" select { x.id; m; again = m }")]
    [Arguments("let m = lower(o.name) select { x.id; m; again = m }")]
    public async Task An_inner_let_that_is_of_one_outer_row_is_not_tied_to_it(string inner)
    {
        await Assert
            .That(Sql($"select {{ o.id; c = (from x in Customer {inner}) }}"))
            .DoesNotContain("num_nulls");
    }

    // Nothing ties a value to the row around after an inner group, and the function may always give the same.
    [Test]
    [Arguments("let m = new_id() select { g.name; m }")]
    [Arguments("let m = new_id() select { g.name; m; again = m }")]
    [Arguments("let m = lower(g.name) select { g.name; m }")]
    public async Task An_inner_let_after_a_group_is_written_where_it_is_read(string inner)
    {
        await Assert
            .That(
                Sql($"select {{ o.id; c = (from x in Customer group x by x.name into g {inner}) }}")
            )
            .DoesNotContain("num_nulls");
    }

    [Test]
    [Arguments(
        "select { o.id; c = (from x in Customer let r = root(x.id) select { v = x.id > 0 ? r : 0.0 }) }"
    )]
    [Arguments("select { o.id; c = (from x in Customer let m = new_id() select { x.id; m }) }")]
    public async Task An_inner_let_that_is_read_once_is_written_where_it_is_read(string clauses)
    {
        var sql = Sql(
            GeneratedOutput.Run(Schema + Root + $"query q() {{ from o in Order {clauses} }}")
        );

        await Assert.That(sql).DoesNotContain("LATERAL (SELECT \"sqrt\"");
        await Assert.That(sql).DoesNotContain("num_nulls");
        await Assert.That(sql).DoesNotContain("OFFSET 0");
    }

    [Test]
    public async Task A_count_calls_nothing_of_a_let_that_only_its_select_reads()
    {
        var sql = Sql(
            GeneratedOutput.Run(
                Schema
                    + Root
                    + "query q() { from o in Order select { o.id; n = count(from x in Customer let r = root(x.id) select r) } }"
            )
        );

        await Assert.That(sql).Contains("count(*)");
        await Assert.That(sql).DoesNotContain("sqrt");
    }

    // An index over 'lower(name)' and a semi-join need the call in the condition itself.
    [Test]
    public async Task A_let_that_is_read_once_leaves_its_call_in_the_condition()
    {
        var sql = Sql(
            "where any(from c in Customer let e = lower(c.name) where e == lower(o.name) select c) select { o.id }"
        );

        await Assert
            .That(sql)
            .Contains(
                "(\"lower\"(CAST(\"c\".\"name\" AS text))) = \"lower\"(CAST(\"o\".\"name\" AS text))"
            );
        await Assert.That(sql).DoesNotContain("LATERAL");
    }

    // A value that names a row, of its query or of the one around, is tied to nothing: the database may compute it once.
    [Test]
    [Arguments(
        """
            select { o.id; n = count(from i in Customer let k = lower(i.name) where k == "a" || k == "b" select i) }
            """,
        """
            FROM "app"."customer" "i" CROSS JOIN LATERAL (SELECT "lower"(CAST("i"."name" AS text)) AS "k" OFFSET 0) "$k" WHERE "$k"."k" = $1 OR "$k"."k" = $2)
            """,
        """
            (WITH "__step1" AS MATERIALIZED (SELECT "lower"("i"."name") AS "$k.k" FROM "app.customer" "i") SELECT count(*)
            """
    )]
    [Arguments(
        """
            where any(from x in Customer let e = lower(x.name) where e == o.name && e != "" select x) select { o.id }
            """,
        """
            FROM "app"."customer" "x" CROSS JOIN LATERAL (SELECT "lower"(CAST("x"."name" AS text)) AS "e" OFFSET 0) "$e" WHERE "$e"."e" = "o"."name" AND "$e"."e" <> $1)
            """,
        """
            EXISTS (WITH "__step1" AS MATERIALIZED (SELECT "lower"("x"."name") AS "$e.e" FROM "app.customer" "x") SELECT 1
            """
    )]
    [Arguments(
        """
            select { o.id; first = (from i in Customer let k = lower(i.name) order by k take 1 select i.id) }
            """,
        """
            FROM "app"."customer" "i" CROSS JOIN LATERAL (SELECT "lower"(CAST("i"."name" AS text)) AS "k" OFFSET 0) "$k" ORDER BY "$k"."k" ASC LIMIT 1)
            """,
        """
            (WITH "__step1" AS MATERIALIZED (SELECT "i"."id", "lower"("i"."name") AS "$k.k" FROM "app.customer" "i") SELECT "i"."id"
            """
    )]
    [Arguments(
        """
            select { o.id; c = (from x in Customer let m = lower(o.name) select { x.id; m; again = m }) }
            """,
        """
            FROM "app"."customer" "x" CROSS JOIN LATERAL (SELECT "lower"(CAST("o"."name" AS text)) AS "m" OFFSET 0) "$m")
            """,
        """
            (WITH "__step1" AS MATERIALIZED (SELECT "x"."id", "lower"("o"."name") AS "$m.m" FROM "app.customer" "x") SELECT "x"."id"
            """
    )]
    public async Task An_inner_let_that_names_a_row_is_tied_to_none(
        string clauses,
        string postgres,
        string sqlite
    )
    {
        var result = GeneratedOutput.Run(Schema + $"query q() {{ from o in Order {clauses} }}");

        await Assert.That(Sql(result)).Contains(postgres);
        await Assert.That(Sql(result, "Sqlite")).Contains(sqlite);
    }

    [Test]
    public async Task On_sqlite_the_step_of_an_inner_let_reads_the_outer_row()
    {
        const string unit =
            "query q() { from o in Order select { o.id; c = (from x in Customer let m = new_id() select { x.id; m; again = m }) } }";

        await Assert
            .That(Sql(GeneratedOutput.Run(Schema + unit), "Sqlite"))
            .Contains("(\"o\".\"id\" <> \"o\".\"id\") IS NOT TRUE");
    }

    [Test]
    public async Task A_let_after_a_group_of_the_main_query_is_as_it_was()
    {
        await Assert
            .That(
                Reported(
                    "query q() { from o in Order group o by o.name into g let m = new_id() select { g.name; m; again = m } }"
                )
            )
            .IsEmpty();
    }

    [Test]
    [Arguments("let m = lower(\"unsent\") select { v = m }", true)]
    [Arguments("let m = lower(\"unsent\") select { v = first_text(o.name, m) }", false)]
    [Arguments("select { v = first_text(o.name, lower(\"unsent\")) }", false)]
    public async Task What_is_not_read_binds_nothing(string clauses, bool isBound)
    {
        const string function = "function first_text(value: String, other: String) { value }\n";

        var result = GeneratedOutput.Run(
            Schema + function + $"query q() {{ from o in Order {clauses} }}"
        );

        await Assert.That(GeneratedOutput.Messages(result)).IsEmpty();
        await Assert.That(Statements(result).Contains("unsent")).IsEqualTo(isBound);
    }

    [Test]
    [Arguments("from o in Order select { o.id; n = net(o.total, o.discount) }")]
    [Arguments("from o in Order where net(o.total, o.discount) > 1 select { o.id }")]
    [Arguments("from o in Order let n = app.net(o.total, o.discount) select { o.id; n }")]
    [Arguments("from o in Order select { o.id; n = given_back(net(o.total, o.discount)) }")]
    [Arguments(
        "from c in Customer select { c.id; n = count(from o in Order where net(o.total, o.discount) > 1 select o) }"
    )]
    public async Task A_view_calls_none(string body)
    {
        const string given = "function given_back(value: Decimal): Decimal = \"abs\"\n";

        var result = GeneratedOutput.Run(
            Schema + given + $"view Read {{ {body} }}\nquery q() {{ from r in Read select r }}"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM374"]);

        await Assert
            .That(GeneratedOutput.Messages(result).Single())
            .Contains("write the expression in the view");
    }

    [Test]
    public async Task A_query_calls_one_over_a_view()
    {
        await Assert
            .That(
                Reported(
                    "view Read { from o in Order select { o.id; o.total; o.discount } }\nquery q() { from r in Read select { v = net(r.total, r.discount) } }"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task What_an_unused_let_reads_of_another_one_is_not_looked_into()
    {
        await Assert
            .That(Reported("query q() { from o in Order let a = 1; let b = a + o.name select o }"))
            .IsEmpty();
    }

    [Test]
    [Arguments("function f(a: Int) { first(a, only_here()) }")]
    [Arguments("function f(a: Int) { let unused = only_here(); a }")]
    [Arguments("function g(a: Int) { first(a, only_here()) } function f(a: Int) { g(a) }")]
    public async Task What_a_body_calls_and_does_not_read_is_called(string functions)
    {
        const string onlyHere = "function only_here(): Uuid = postgres::\"gen_random_uuid\"\n";
        const string query = "\nquery q() { from o in Order select { v = f(o.count) } }";

        var result = GeneratedOutput.Run(Schema + onlyHere + functions + query);

        await Assert.That(GeneratedOutput.Messages(result)).IsEmpty();

        await Assert
            .That(
                result
                    .Results.Single()
                    .GeneratedSources.Any(x =>
                        x.SourceText.ToString()
                            .Contains("function 'only_here' has no name for sqlite")
                    )
            )
            .IsTrue();
    }

    [Test]
    public async Task What_the_body_does_not_read_is_not_written()
    {
        await Assert
            .That(Sql("select { v = first(o.count, new_id()) }"))
            .DoesNotContain("gen_random_uuid");
    }

    [Test]
    [Arguments("query q() { from o in Order select { v = o.count > 1 && pair(new_id()) } }")]
    [Arguments("query q() { from o in Order where o.count > 1 || pair(new_id()) select o }")]
    [Arguments(
        "query q(a: Int?) { from o in Order where pair(new_id()) && o.id == a when a select o }"
    )]
    [Arguments(
        "query q() { from c in Customer select { v = count(from o in Order where pair(new_id()) select o) } }"
    )]
    [Arguments("mutation m() { delete Order o where pair(new_id()) }")]
    [Arguments(
        "query q() { from o in Order group o by o.name into g order by g.name take 2 where pair(new_id()) == (g.name != \"x\") select { name = g.name } }"
    )]
    [Arguments(
        "query q() { from o in Order group o by o.name into g order by g.name take 2 select { name = g.name; v = pair(new_id()) } }"
    )]
    [Arguments(
        "query q() { from o in Order join c in Customer on c.id == o.count && pair(new_id()) select o }"
    )]
    [Arguments(
        "function joined(text: String) { text + text }\nquery q() { from o in Order join c in Customer on c.id == o.count order by o.id take 2 where o.id > 0 select { o.id; v = joined(lower(c.name)) } }"
    )]
    public async Task What_may_change_and_cannot_be_computed_once_is_refused(string unit)
    {
        await Assert.That(Reported(unit)).Contains("ORM703");
    }

    [Test]
    [Arguments("function f(a: Int) { count(a) }", "ORM700")]
    [Arguments("function f(a: Int) { count(from o in Order select o) }", "ORM700")]
    [Arguments("function f(a: Int) { (from o in Order take 1 select o.id) }", "ORM700")]
    [Arguments("function f(a: Int) { from o in Order select o.id }", "ORM700")]
    [Arguments("function f(a: Int) { session.tenant }", "ORM700")]
    [Arguments("function f(a: Int): Int { f(a) }", "ORM701")]
    [Arguments("function f(a: Int): String { a }", "ORM702")]
    [Arguments("function f(a: Int?): Int { a }", "ORM702")]
    [Arguments("function f(a: Int): Long { a }", "ORM702")]
    [Arguments("function f(a: Int) { a > 1 ? a : (pair(new_id()) ? 1 : 2) }", "ORM703")]
    [Arguments("function f(a: List<Int>) { 1 }", "ORM370")]
    [Arguments("function f(a: Int) { let a = 1; a }", "ORM370")]
    [Arguments("function f(a: Int) { return a }", "ORM370")]
    [Arguments("function f(lower: Int) { lower }", "ORM370")]
    [Arguments("function f(a: Int) { nothing(a) }", "ORM372")]
    [Arguments("function f(a: Int) { twice(new_id()) }", "ORM373")]
    [Arguments("function f(a: Int) { twice(a, a) }", "ORM373")]
    [Arguments("function f(a: Int)", "ORM001")]
    [Arguments("function f(a: Int) { }", "ORM001")]
    [Arguments("function f(a: Int) { a; a }", "ORM001")]
    [Arguments("function f(a: Int) { let b = 1 }", "ORM001")]
    public async Task What_is_wrong_with_a_function_is_told_once_in_it(string function, string code)
    {
        const string Calls =
            "query q() { from o in Order select { a = f(o.count); b = f(o.count) } }";

        await Assert.That(Reported($"{function}\n{Calls}")).IsEquivalentTo([code]);
        await Assert.That(Reported(function)).IsEquivalentTo([code]);
    }

    // #368: a function takes value types, one of the database as much as one with a body.
    [Test]
    [Arguments("function f(a: Instant) { a }")]
    [Arguments("function f(a: Instant?) { a }")]
    [Arguments("function f(a: Moment) { a }")]
    [Arguments("function f(a: DateTime): Instant { a }")]
    [Arguments("function f(a: Instant): Bool = \"f\"")]
    [Arguments("function f(a: DateTime): Instant = \"f\"")]
    public async Task A_scalar_is_refused_with_the_type_to_write(string function)
    {
        var told = GeneratedOutput
            .Run(Schema + "scalar Instant extending DateTime\nalias Moment = Instant\n" + function)
            .Diagnostics;

        await Assert.That(told.Select(x => x.Id)).IsEquivalentTo(["ORM370"]);

        await Assert
            .That(told[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .Contains("the scalar 'Instant'")
            .And.Contains("write 'DateTime'");
    }

    // What the message says to write takes the members and the parameters of the scalar as they are.
    [Test]
    [Arguments("scalar Instant extending DateTime")]
    [Arguments(
        "scalar Instant extending DateTime @csharp(\"App.Instant\", converter: \"App.InstantConverter\")"
    )]
    public async Task The_type_below_a_scalar_takes_its_values(string scalar)
    {
        var declarations = $$"""
            {{scalar}}
            entity Visit { id: Int @primary; at: Instant }
            function local_day(at: DateTime) { (at in zone "America/Sao_Paulo").date }
            function day_of(at: DateTime): Date = postgres::"app.day_of", sqlite::"day_of"
            query q(since: Instant) {
              from v in Visit
              where local_day(v.at) > local_day(since) && day_of(v.at) > day_of(since)
              select { day = local_day(v.at) }
            }
            """;

        await Assert.That(Reported(declarations)).IsEmpty();
    }

    [Test]
    [Arguments("function net(a: Int) { a }")]
    [Arguments("function lower(a: Int) { a }")]
    [Arguments("function twice(a: Int): Int = \"abs\"")]
    public async Task A_name_is_of_one_function_of_either_kind(string function)
    {
        await Assert.That(Reported(function)).IsEquivalentTo(["ORM371"]);
    }

    [Test]
    public async Task A_circle_is_told_once_with_its_path()
    {
        var result = GeneratedOutput.Run(
            Schema
                + """
                function a(x: Int): Int { b(x) }
                function b(x: Int): Int { c(x) }
                function c(x: Int): Int { a(x) }
                function d(x: Int): Int { a(x) }
                query q() { from o in Order select { v = d(o.count) } }
                """
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM701"]);
        await Assert.That(GeneratedOutput.Messages(result).Single()).Contains("a → b → c → a");
    }

    [Test]
    [Arguments("select { v = twice(o.name) }", "ORM373")]
    [Arguments("select { v = twice() }", "ORM373")]
    [Arguments("select { v = net(o.discount, o.discount) }", "ORM373")]
    [Arguments("select { v = first(o.count, o.name) }", "ORM373")]
    public async Task What_is_wrong_with_a_call_is_told_at_the_call(string clauses, string code)
    {
        await Assert
            .That(Reported($"query q() {{ from o in Order {clauses} }}"))
            .IsEquivalentTo([code]);
    }

    [Test]
    [Arguments("entity T { id: Int @primary @default(twice(1)) }", "ORM156")]
    [Arguments("entity T { id: Int @primary; n: Int; rules { index(twice(n)) } }", "ORM508")]
    [Arguments("entity T { id: Int @primary; n: Int; rules { check(twice(n) > 1) } }", "ORM374")]
    [Arguments(
        "entity T { id: Int @primary; n: Int; rules { postgres::policy(twice(n) > 1) } }",
        "ORM374"
    )]
    public async Task What_the_database_keeps_calls_none(string entity, string code)
    {
        await Assert.That(Reported(entity)).IsEquivalentTo([code]);
    }

    [Test]
    public async Task A_call_that_becomes_too_large_is_refused()
    {
        var functions = string.Join(
            "\n",
            Enumerable
                .Range(1, 14)
                .Select(i => $"function g{i}(x: Int): Int {{ g{i - 1}(x) + g{i - 1}(x) }}")
        );

        await Assert
            .That(Reported("function g0(x: Int): Int { x + x }\n" + functions))
            .IsEquivalentTo(["ORM704"]);
    }

    [Test]
    public async Task A_chain_that_is_too_long_is_refused_once()
    {
        var functions = string.Join(
            "\n",
            Enumerable.Range(1, 2000).Select(i => $"function g{i}(x: Int): Int {{ g{i - 1}(x) }}")
        );

        await Assert
            .That(Reported("function g0(x: Int): Int { x }\n" + functions))
            .IsEquivalentTo(["ORM704"]);
    }

    [Test]
    public async Task What_comes_after_a_body_that_is_not_closed_is_read()
    {
        await Assert
            .That(Reported("function f(a: Int) {\n  a +\n\nentity Late { id: Int @primary }"))
            .DoesNotContain("ORM004");
    }

    private static string[] Reported(string text) =>
        [.. GeneratedOutput.Ids(GeneratedOutput.Run(Schema + text))];

    private static string Sql(string clauses) =>
        Sql(GeneratedOutput.Run(Schema + $"query q() {{ from o in Order {clauses} }}"));

    private static string Sql(GeneratorDriverRunResult result, string database = "PostgreSql")
    {
        return string.Join(
                "\n",
                result
                    .Results.Single()
                    .GeneratedSources.Where(x =>
                        x.HintName.Contains("Queries")
                        && x.HintName.EndsWith($"{database}.g.cs", StringComparison.Ordinal)
                    )
                    .Select(x => x.SourceText.ToString())
            )
            .Replace("\\\"", "\"")
            .Replace("\"\"", "\"");
    }

    // All that is generated but the text of the schema, which is kept as it is written.
    private static string Statements(GeneratorDriverRunResult result) =>
        string.Join(
            "\n",
            result
                .Results.Single()
                .GeneratedSources.Select(x => x.SourceText.ToString())
                .Where(x => !x.Contains("module app"))
        );

    private static int Count(string text, string part) =>
        (text.Length - text.Replace(part, string.Empty).Length) / part.Length;
}
