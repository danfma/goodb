using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 106: an index over a member that an <c>extension</c> computes of the row.</summary>
public sealed class IndexedMemberTests
{
    private const string Extensions = """
        module shop

        function fold(value: String): String = "fold"
        @pure function plain(value: String): String = "plain"
        function server_only(value: String): String = postgres::"server_only"
        function stamp(): DateTime { now() }
        function is_last(value: String): Bool { ends_with(value, "z") }
        function half(value: Int): Int { value / 2 }

        extension Date { quarter: Int { (this.month + 2) / 3 } }

        extension Sale {
          net: Decimal { this.total - (this.discount ?? 0) }
          net_twice { this.net * 2 }
          quarter { this.day.quarter }
          label { this.note ?? "none" }
          folded { fold(this.code) }
          folded_twice { let f = fold(this.code); f + f }
          plain_twice { let f = plain(this.code); f + f }
          on_server { server_only(this.code) }
          half_of_amount { half(this.amount + 1) }
          size { this.amount > 10 ? "big" : "small" }
          of_customer { this.customer.id * 10 }
          age { this.added < now() }
          old { this.added < stamp() }
          local { (this.added in zone "America/Sao_Paulo").date }
          fixed { 42 }
          dear { this.total > 10 }
          ends { ends_with(this.code, "x") }
          ends_within { is_last(this.code) ? 1 : this.amount }
          starts { starts_with(this.code, "select") }
          broken { this.nothing }
        }

        extension Customer { initial { this.name } }
        """;

    private const string Members =
        "id: Int @primary; total: Decimal; discount: Decimal?; amount: Int; day: Date; note: String?; code: String; "
        + "added: DateTime; customer: Customer;";

    private const string Keyed =
        "module shop\n"
        + "extension Sale { net { this.total - 1 } }\n"
        + "entity Sale { id: Int @primary; total: Int; code: String; rules { unique(net); } }\n";

    private const string Doubled =
        "module shop\n"
        + "extension Sale { doubled { this.total * 2 } again { this.code } noted { this.note } of_shop { this.shop.id } }\n"
        + "entity Shop { id: Int @primary }\n"
        + "entity Sale { id: Int @primary; total: Int; code: String; note: String?; shop: Shop; rules { RULES } }\n";

    [Test]
    [Arguments(
        "index(net);",
        "CREATE INDEX IF NOT EXISTS \"sale_net_idx\" ON \"shop\".\"sale\" ((\"total\" - (COALESCE(\"discount\", '0'::numeric))))"
    )]
    [Arguments(
        "index(plain_twice);",
        "\"sale_plain_twice_idx\" ON \"shop\".\"sale\" ((\"plain\"(CAST(\"code\" AS text)) || \"plain\"(CAST(\"code\" AS text))))"
    )]
    [Arguments(
        "unique(net);",
        "CREATE UNIQUE INDEX IF NOT EXISTS \"sale_net_key\" ON \"shop\".\"sale\" ((\"total\" - (COALESCE(\"discount\", '0'::numeric))))"
    )]
    [Arguments(
        "postgres::index(net desc, amount, include: (code));",
        "\"sale_net_amount_idx\" ON \"shop\".\"sale\" ((\"total\" - (COALESCE(\"discount\", '0'::numeric))) DESC, \"amount\") INCLUDE (\"code\")"
    )]
    [Arguments(
        "index(amount, label asc, where: amount > 0, name: \"one\");",
        "CREATE INDEX IF NOT EXISTS \"one\" ON \"shop\".\"sale\" (\"amount\", (COALESCE(\"note\", 'none'::text))) WHERE"
    )]
    [Arguments("index(quarter);", "((CAST(extract(month FROM \"day\") AS integer) + 2) / 3)")]
    [Arguments("index(net_twice);", "* '2'::numeric")]
    [Arguments("index(folded);", "(\"fold\"(")]
    [Arguments("postgres::index(on_server);", "(\"server_only\"(")]
    [Arguments("index(half_of_amount);", "(\"amount\" + 1) / 2")]
    [Arguments(
        "index(size);",
        "(CASE WHEN (\"amount\" > 10) THEN 'big'::text ELSE 'small'::text END)"
    )]
    [Arguments("index(starts);", "(starts_with(")]
    [Arguments("postgres::index(ends);", "reverse(")]
    [Arguments("postgres::index(ends_within);", "reverse(")]
    [Arguments("index(of_customer);", "(\"customer_id\" * 10)")]
    public async Task The_index_is_over_the_body(string rule, string expected)
    {
        await Assert.That(Reported(rule)).IsEmpty();
        await Assert.That(Generated(rule)).Contains(expected);
    }

    [Test]
    [Arguments("index(dear);", "ORM508", "SQLite")]
    [Arguments("unique(dear, id);", "ORM508", "SQLite")]
    [Arguments("index(ends);", "ORM508", "SQLite")]
    [Arguments("unique(ends_within, id);", "ORM508", "SQLite")]
    [Arguments("index(age);", "ORM508", "now()")]
    [Arguments("index(old);", "ORM508", "now()")]
    [Arguments("index(local);", "ORM508", "time zone")]
    [Arguments("index(fixed);", "ORM508", "same value")]
    [Arguments("index(folded_twice);", "ORM508", "more than once")]
    [Arguments("index(on_server);", "ORM508", "SQLite")]
    [Arguments("index(net, net);", "ORM508", "twice")]
    [Arguments("index(initial);", "ORM031", "initial")]
    [Arguments("postgres::index(id, code, include: (net));", "ORM508", "computed")]
    [Arguments("index((total - 1));", "ORM001", "expected an argument value")]
    public async Task What_no_index_may_be_over_is_refused(string rule, string code, string why)
    {
        var reported = Reported(rule);

        await Assert.That(reported).HasSingleItem();
        await Assert.That(reported[0]).StartsWith(code);
        await Assert.That(reported[0]).Contains(why);
    }

    // It is an index of an expression, and no key that the members name, as one over a call is (101).
    [Test]
    [Arguments(
        "insert Sale s matched by s.net { s.id = id; s.total = 1; s.code = \"a\" } else discard"
    )]
    [Arguments(
        "insert Sale s matched by s.net { s.id = id; s.total = 1; s.code = \"a\" } else update { s.code = \"b\" }"
    )]
    public async Task A_unique_over_it_is_no_target_of_a_conflict(string command)
    {
        var said = string.Join(
            "\n",
            Filled.Diagnostics(Keyed + $"mutation put(id: Int) {{ {command} }}")
        );

        await Assert.That(said).Contains("net");
        await Assert.That(said).Contains("ORM");
        await Assert.That(said).DoesNotContain("CS8785");
    }

    [Test]
    public async Task A_conflict_without_a_target_meets_it()
    {
        await Assert
            .That(
                Filled.Diagnostics(
                    Keyed
                        + "mutation put(id: Int) { insert Sale s { s.id = id; s.total = 1; s.code = \"a\" } else discard }"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task A_trait_gives_its_entities_the_index()
    {
        const string schema =
            "module shop\n"
            + "trait Priced { total: Int; rules { index(doubled); } }\n"
            + "extension Priced { doubled { this.total * 2 } }\n"
            + "entity Sale extending Priced { id: Int @primary }\n"
            + "entity Item extending Priced { id: Int @primary }\n";

        var sql = Filled.Generated(schema, "").Replace("\\\"", "\"").Replace("\"\"", "\"");

        await Assert
            .That(sql)
            .Contains("\"sale_doubled_idx\" ON \"shop\".\"sale\" ((\"total\" * 2))");

        await Assert
            .That(sql)
            .Contains("\"item_doubled_idx\" ON \"shop\".\"item\" ((\"total\" * 2))");
    }

    [Test]
    public async Task A_materialized_view_has_no_index_over_it()
    {
        const string schema =
            "module shop\n"
            + "entity Sale { id: Int @primary; total: Int }\n"
            + "@materialized\nview Top { from s in Sale select { s.id; s.total } rules { index(net) } }\n"
            + "extension Top { net { this.total - 1 } }\n";

        // One over its own member is right, so that what is said is of the computed one.
        await Assert
            .That(Filled.Diagnostics(schema.Replace("index(net)", "index(total)")))
            .IsEmpty();

        await Assert.That(string.Join("\n", Filled.Diagnostics(schema))).Contains("'net'");
    }

    [Test]
    public async Task Two_that_say_the_same_are_one_index()
    {
        const string inherited =
            "module shop\n"
            + "trait Priced { total: Int; rules { index(doubled); } }\n"
            + "extension Priced { doubled { this.total * 2 } }\n"
            + "entity Sale extending Priced { id: Int @primary; rules { index(doubled); } }\n";

        foreach (var schema in new[] { WithRules("index(doubled); index(doubled);"), inherited })
        {
            await Assert.That(Filled.Diagnostics(schema)).IsEmpty();

            await Assert
                .That(Filled.Generated(schema, "").Split("sale_doubled_idx\\\" ON").Length)
                .IsLessThanOrEqualTo(3);
        }
    }

    [Test]
    [Arguments("unique(id, doubled, distinct_nulls: false);", "ORM510")]
    [Arguments("unique(id, again, distinct_nulls: false);", "ORM510")]
    [Arguments("unique(id, noted, distinct_nulls: false);", null)]
    [Arguments("unique(note, doubled, distinct_nulls: false);", null)]
    public async Task Nulls_that_are_the_same_need_a_member_that_may_be_null(
        string rule,
        string? code
    ) => await SaysOnly(rule, code);

    [Test]
    [Arguments("postgres::index(again, include: (code));", "ORM508")]
    [Arguments("index(again, code);", "ORM508")]
    [Arguments("index(code, again);", "ORM508")]
    [Arguments("index(shop, of_shop);", "ORM508")]
    [Arguments("index(again, id);", null)]
    public async Task One_that_is_a_column_is_not_beside_that_column(string rule, string? code) =>
        await SaysOnly(rule, code);

    private static async Task SaysOnly(string rule, string? code)
    {
        var said = Filled.Diagnostics(WithRules(rule));

        await Assert.That(said.Length).IsEqualTo(code is null ? 0 : 1);
        await Assert.That(string.Join("\n", said)).Contains(code ?? "");
    }

    private static string WithRules(string rules) => Doubled.Replace("RULES", rules);

    // A view has its index in the schema of the module, where a table has one of the name already.
    [Test]
    public async Task The_index_of_a_view_does_not_take_the_name_of_one()
    {
        const string schema =
            "module shop\n"
            + "entity Sale { id: Int @primary; total: Int; rules { index(doubled) } }\n"
            + "extension Sale { doubled { this.total * 2 } }\n"
            + "@materialized\nview Top { from s in Sale select { s.id; s.total } rules { index(total, name: \"sale_doubled_idx\") } }\n";

        await Assert.That(string.Join("\n", Filled.Diagnostics(schema))).Contains("ORM032");
    }

    [Test]
    public async Task Two_modules_of_SQLite_are_told_to_name_it()
    {
        static (string, string) Module(string name) =>
            (
                $"schema/{name}.goql",
                $"module {name}\nentity Sale {{ id: Int @primary; total: Int; rules {{ index(doubled) }} }}\n"
                    + "extension Sale { doubled { this.total * 2 } }\n"
            );

        var said = Filled.DiagnosticsOfSchemas(Module("a"), Module("b"));

        await Assert.That(string.Join("\n", said)).Contains("ORM032 'sale_doubled_idx'");
        await Assert.That(string.Join("\n", said)).Contains("'name:'");
    }

    // What is wrong with the body is said there alone.
    [Test]
    public async Task A_broken_body_says_nothing_of_the_index()
    {
        foreach (var rule in new[] { "index(broken);", "unique(broken, id);" })
        {
            await Assert
                .That(Filled.Diagnostics(Schema(rule)))
                .IsEquivalentTo(Filled.Diagnostics(Schema("index(id, code);")));
        }
    }

    private static string[] Reported(string rule) =>
        Filled.Diagnostics(Schema(rule).Replace("  broken { this.nothing }\n", ""));

    private static string Generated(string rule) =>
        Filled
            .Generated(Schema(rule).Replace("  broken { this.nothing }\n", ""), "")
            .Replace("\\\"", "\"")
            .Replace("\"\"", "\"");

    private static string Schema(string rule) =>
        $"{Extensions}\nentity Customer {{ id: Int @primary; name: String }}\n"
        + $"entity Sale {{ {Members} rules {{ {rule} }} }}";
}
