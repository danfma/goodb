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
        "query q() { from o in Order join c in Customer on c.id == o.count && pair(new_id()) select o }"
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
    [Arguments("function f(a: Int) { session::tenant }", "ORM700")]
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

    private static string Sql(GeneratorDriverRunResult result)
    {
        return string.Join(
                "\n",
                result
                    .Results.Single()
                    .GeneratedSources.Where(x =>
                        x.HintName.Contains("Queries")
                        && x.HintName.EndsWith("PostgreSql.g.cs", StringComparison.Ordinal)
                    )
                    .Select(x => x.SourceText.ToString())
            )
            .Replace("\\\"", "\"")
            .Replace("\"\"", "\"");
    }

    private static int Count(string text, string part) =>
        (text.Length - text.Replace(part, string.Empty).Length) / part.Length;
}
