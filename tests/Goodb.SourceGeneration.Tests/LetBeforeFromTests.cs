using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A <c>let</c> before <c>from</c>, which is one value for the whole query (107): its SQL, and where it is refused.
/// </summary>
public sealed class LetBeforeFromTests
{
    private const string Schema = """
        module app

        function new_id(): Uuid = "gen_random_uuid"
        function rate(day: Date): Decimal = "rate"
        function pair(value: Uuid): Bool { value == value }
        session tenant: Int

        entity Customer {
          id: Int @primary
          sales: Set<Sale>(owner: customer)
        }

        entity Sale {
          id: Int @primary
          customer: Customer
          day: Date
          amount: Decimal
        }
        """;

    private const string Held =
        "calls a function of the database, and is one value for each row around its query";

    private const string HeldBatch =
        "WITH \"$batch\" AS MATERIALIZED (SELECT \"gen_random_uuid\"() AS \"v\") ";

    private const string HeldMost =
        "WITH \"$most\" AS MATERIALIZED (SELECT (SELECT max(\"s#2\".\"id\") FROM \"app\".\"sale\" \"s#2\") AS \"v\")";

    private const string TaggedRows =
        "WITH \"$rows\" AS MATERIALIZED (SELECT \"__rows\".\"id\", \"__rows\".\"tag\" FROM (SELECT \"s\".\"id\", CAST(\"gen_random_uuid\"() AS uuid) AS \"tag\" FROM \"app\".\"sale\" \"s\") \"__rows\") ";

    // What calls nothing and reads no row is the same wherever it is written.
    [Test]
    [Arguments(
        "query q(a: Int) { let n = a + 1; from s in Sale where s.id > n select { s.id; n } }",
        "SELECT \"s\".\"id\", ($1 + $2) FROM \"app\".\"sale\" \"s\" WHERE \"s\".\"id\" > ($1 + $2)"
    )]
    [Arguments(
        "query q() { let at = now(); from s in Sale select { s.id; at } }",
        "SELECT \"s\".\"id\", (now()) FROM \"app\".\"sale\" \"s\""
    )]
    [Arguments(
        "query q() { let t = session.tenant; from s in Sale where s.id == t select { s.id } }",
        "SELECT \"id\" FROM \"app\".\"sale\" WHERE \"id\" = ($1)"
    )]
    [Arguments(
        "query q() { let batch = new_id(); let same = batch; from s in Sale select { s.id } }",
        "SELECT \"id\" FROM \"app\".\"sale\""
    )]
    [Arguments(
        "query q() { from c in Customer select { c.id; n = count(let v = c.id + 1 from o in c.sales where o.id == v) } }",
        "SELECT \"c\".\"id\", (SELECT CAST(count(*) AS integer) FROM \"app\".\"sale\" \"o\" WHERE \"o\".\"customer_id\" = \"c\".\"id\" AND \"o\".\"id\" = (\"c\".\"id\" + $1)) FROM \"app\".\"customer\" \"c\""
    )]
    public async Task A_value_that_calls_nothing_is_written_in_its_place(string unit, string sql) =>
        await Assert.That(Statements(unit)).Contains(sql);

    [Test]
    [Arguments(
        "query q() { let batch = new_id(); from s in Sale order by s.id take 3 select { s.id; batch; again = batch } }",
        HeldBatch
            + "SELECT \"s\".\"id\", (SELECT \"v\" FROM \"$batch\"), (SELECT \"v\" FROM \"$batch\") FROM \"app\".\"sale\" \"s\" ORDER BY \"s\".\"id\" ASC LIMIT 3"
    )]
    [Arguments(
        "query q() { let batch = new_id(); from s in Sale group s by s.day into g select { g.day; batch } }",
        HeldBatch
            + "SELECT \"s\".\"day\", (SELECT \"v\" FROM \"$batch\") FROM \"app\".\"sale\" \"s\" GROUP BY \"s\".\"day\""
    )]
    [Arguments(
        "query q() { let most = max(from s in Sale select s.id); from s in Sale where s.id < most select { s.id; most } }",
        "WITH \"$most\" AS MATERIALIZED (SELECT (SELECT max(\"s#2\".\"id\") FROM \"app\".\"sale\" \"s#2\") AS \"v\") SELECT \"s\".\"id\", (SELECT \"v\" FROM \"$most\") FROM \"app\".\"sale\" \"s\" WHERE \"s\".\"id\" < (SELECT \"v\" FROM \"$most\")"
    )]
    [Arguments(
        "query q() { from e in (let batch = new_id() from s in Sale select { s.id; batch }) select e }",
        HeldBatch
            + "SELECT \"e\".\"id\", \"e\".\"batch\" FROM (SELECT \"s\".\"id\", CAST((SELECT \"v\" FROM \"$batch\") AS uuid) AS \"batch\" FROM \"app\".\"sale\" \"s\") \"e\""
    )]
    public async Task Another_value_is_computed_once_at_the_start_of_the_statement(
        string unit,
        string sql
    ) => await Assert.That(Statements(unit)).Contains(sql);

    // PostgreSQL searches no index by what is computed of a held value in the filter, where a policy holds the role (#406).
    [Test]
    [Arguments(
        "query q(a: Int) { let most = max(from s in Sale select s.id); let next = most + a; from s in Sale where s.id > next select { s.id; next } }",
        HeldMost
            + ", \"$next\" AS MATERIALIZED (SELECT (SELECT \"v\" FROM \"$most\") + $1 AS \"v\") SELECT \"s\".\"id\", (SELECT \"v\" FROM \"$next\") FROM \"app\".\"sale\" \"s\" WHERE \"s\".\"id\" > (SELECT \"v\" FROM \"$next\")"
    )]
    [Arguments(
        "query q(a: Int) { let most = max(from s in Sale select s.id); from c in Customer select { c.id; n = count(let next = most + a from o in c.sales where o.id > next) } }",
        ", \"$next\" AS MATERIALIZED (SELECT (SELECT \"v\" FROM \"$most\") + $1 AS \"v\") SELECT \"c\".\"id\", (SELECT CAST(count(*) AS integer) FROM \"app\".\"sale\" \"o\" WHERE \"o\".\"customer_id\" = \"c\".\"id\" AND \"o\".\"id\" > (SELECT \"v\" FROM \"$next\"))"
    )]
    public async Task A_value_that_is_computed_from_a_held_one_is_held_too(
        string unit,
        string sql
    ) => await Assert.That(Statements(unit)).Contains(x => x.Contains(sql));

    // The name alone computes nothing, a view is left for who reads it, and the parameter of a 'when' may not be sent.
    [Test]
    [Arguments(
        "query q() { let most = max(from s in Sale select s.id); let same = (most); from s in Sale where s.id < same select { s.id } }"
    )]
    [Arguments(
        "query q(a: Int) { let most = max(from s in Sale select s.id); from c in Customer select { c.id; n = count(let next = c.id + most from o in c.sales where o.id > next) } }"
    )]
    [Arguments(
        "query q(a: Int?) { let most = max(from s in Sale select s.id); from c in Customer where any(let next = most + a from o in c.sales where o.id > next) when a select { c.id } }"
    )]
    [Arguments(
        "view Part { let batch = new_id(); let isSame = batch is null; from s in Sale select { s.id; isSame } }"
    )]
    public async Task What_computes_nothing_for_the_whole_statement_is_written_in_its_place(
        string unit
    )
    {
        var statements = Statements(unit).Where(x => x.Contains("MATERIALIZED")).ToList();

        await Assert.That(statements).IsNotEmpty();

        await Assert
            .That(statements)
            .DoesNotContain(x =>
                x.Contains("\"$next\" AS")
                || x.Contains("\"$same\" AS")
                || x.Contains("\"$isSame\" AS")
            );
    }

    // SQLite gives a 'now()' in a 'WITH' the time of its first read, so there it stays where it is read.
    [Test]
    public async Task A_now_beside_a_held_value_is_held_on_PostgreSql_alone()
    {
        var statements = Statements(
            "query q() { let most = max(from s in Sale select s.id); let at = most > 1 ? now() : null; let late = at is null; from s in Sale where s.id < most select { s.id; at; late } }"
        );

        var ofNow = statements.Where(x => x.Contains("$most")).ToList();

        await Assert.That(ofNow.Count(x => x.Contains("\"$at\" AS MATERIALIZED"))).IsEqualTo(1);
        await Assert.That(ofNow.Count(x => x.Contains("\"$late\" AS MATERIALIZED"))).IsEqualTo(1);
        await Assert.That(ofNow).Contains(x => !x.Contains("$at") && !x.Contains("$late"));
    }

    [Test]
    [Arguments(
        "query q() { from c in Customer select { c.id; rows = (let v = new_id() from o in c.sales select { o.id; v }) } }",
        "\"c\".\"id\" IS NULL OR TRUE"
    )]
    [Arguments(
        "query q() { from c in Customer join s in Sale on s.customer.id == c.id select { c.id; rows = (let v = new_id() from o in c.sales select { o.id; v }) } }",
        "\"c\".\"id\" IS NULL OR \"s\".\"id\" IS NULL OR TRUE"
    )]
    public async Task In_parentheses_a_call_is_made_for_each_row_around_them(
        string unit,
        string tie
    )
    {
        var statements = Statements(unit);

        await Assert
            .That(statements)
            .Contains(x =>
                x.Contains(
                    $"CROSS JOIN LATERAL (SELECT \"gen_random_uuid\"() AS \"v\" WHERE ({tie}) OFFSET 0) \"$v\""
                )
            );

        await Assert
            .That(statements)
            .Contains(x =>
                x.Contains("\"gen_random_uuid\"() AS \"$v.v\" FROM \"app.customer\" \"c\"")
            );
    }

    [Test]
    [Arguments("from e in rows also rows select e", true)]
    [Arguments("from c in Customer select { c.id; rows }", true)]
    [Arguments("from c in Customer where count(rows) > c.id select { c.id }", true)]
    [Arguments("select { rows; n = count(rows) }", true)]
    [Arguments("let other = rows; from e in other also rows select e", true)]
    [Arguments("from e in rows select e", false)]
    [Arguments("select { rows }", false)]
    public async Task The_rows_of_a_call_are_held_where_they_are_read_more_than_once(
        string reading,
        bool isHeld
    )
    {
        var statements = Statements(
            $"query q() {{ let rows = (from s in Sale select {{ s.id; tag = new_id() }}); {reading} }}"
        );

        await Assert
            .That(statements.Any(x => x.StartsWith(TaggedRows, System.StringComparison.Ordinal)))
            .IsEqualTo(isHeld);

        await Assert.That(statements.Any(x => x.Contains("MATERIALIZED"))).IsEqualTo(isHeld);
    }

    // Its rows are the same each time, so the database may choose how to read them.
    [Test]
    public async Task A_named_query_that_calls_nothing_is_written_where_it_is_read()
    {
        var statements = Statements(
            "query q() { let rows = (from s in Sale select { s.id }); from e in rows also rows select e }"
        );

        await Assert
            .That(statements)
            .Contains(
                "SELECT \"e\".\"id\" FROM (SELECT \"s\".\"id\" FROM \"app\".\"sale\" \"s\" UNION ALL SELECT \"s\".\"id\" FROM \"app\".\"sale\" \"s\") \"e\""
            );
    }

    [Test]
    [Arguments(
        "view Part { let most = max(from s in Sale select s.id); from s in Sale select { s.id; most; rest = most - s.id } }",
        "AS SELECT \"s\".\"id\", ((SELECT max(\"s#2\".\"id\") FROM \"app\".\"sale\" \"s#2\")), ((SELECT max(\"s#2\".\"id\") FROM \"app\".\"sale\" \"s#2\")) - \"s\".\"id\" FROM"
    )]
    [Arguments(
        "view Part { let batch = new_id(); from s in Sale select { s.id; batch } }",
        "AS " + HeldBatch + "SELECT \"s\".\"id\", (SELECT \"v\" FROM \"$batch\") FROM"
    )]
    [Arguments(
        "view Part { let rows = (from s in Sale select { s.id; tag = new_id() }); from e in rows also rows select { e.id; e.tag } }",
        "AS " + TaggedRows + "SELECT \"e\".\"id\", \"e\".\"tag\" FROM"
    )]
    public async Task A_view_holds_only_what_calls_a_function(string view, string sql) =>
        await Assert
            .That(Statements(view))
            .Contains(x =>
                x.StartsWith("CREATE VIEW \"app\".\"part\"", System.StringComparison.Ordinal)
                && x.Contains(sql)
            );

    [Test]
    [Arguments(
        "let x = s.amount; from s in Sale select { s.id; x }",
        "ORM022",
        "s",
        "written after that 'from'"
    )]
    [Arguments(
        "let x = count(c.sales); from c in Customer select { c.id; x }",
        "ORM022",
        "c",
        "written after that 'from'"
    )]
    [Arguments(
        "let x = (from s in c.sales select s.id); from c in Customer select { c.id; x }",
        "ORM022",
        "c",
        "written after that 'from'"
    )]
    [Arguments(
        "let x = s; from s in Sale select { s.id; x }",
        "ORM022",
        "s",
        "written after that 'from'"
    )]
    [Arguments(
        "let x = c.id; from s in Sale join c in Customer on c.id == s.customer.id select { s.id; x }",
        "ORM022",
        "c",
        "written after that 'from'"
    )]
    [Arguments(
        "let r = (from s in Sale select s.day); from s in Sale where s.day == r select { s.id }",
        "ORM143",
        "r",
        "as 'max(from s in Sale select s.day)'"
    )]
    [Arguments(
        "let n = 3; from s in Sale order by s.id take n select { s.id }",
        "ORM012",
        "n",
        "'n' is a 'let', and what stands here is a parameter or a number"
    )]
    [Arguments(
        "let b = 1; let b = 2; from s in Sale select { s.id; b }",
        "ORM064",
        "b",
        "a 'let' of the query has it"
    )]
    [Arguments(
        "let s = 1; from s in Sale select { s.id }",
        "ORM064",
        "s",
        "a 'let' of the query has it"
    )]
    [Arguments(
        "let b = 1; from s in Sale let b = s.id select { s.id; b }",
        "ORM064",
        "b",
        "a 'let' of the query has it"
    )]
    [Arguments(
        "let p = 1; from s in Sale select { s.id; p }",
        "ORM064",
        "p",
        "a parameter of the unit has it"
    )]
    [Arguments(
        "let b = 1; from c in Customer select { c.id; r = (from b in c.sales select b.id) }",
        "ORM064",
        "b",
        "a 'let' of the query has it"
    )]
    public async Task What_it_cannot_be_is_said_at_its_place(
        string body,
        string id,
        string at,
        string message
    )
    {
        var said = Said($"query q(p: Int) {{ {body} }}");

        await Assert.That(said.Count).IsEqualTo(1);
        await Assert.That(said[0].Id).IsEqualTo(id);
        await Assert.That(said[0].At).IsEqualTo(at);
        await Assert.That(said[0].Message).Contains(message);
    }

    [Test]
    [Arguments(
        "query q() { from c in Customer join s in Sale on s.id == c.id && count(let v = new_id() from o in Sale where pair(v) == (o.id > 0)) > 0 select { c.id } }"
    )]
    [Arguments(
        "query q() { from c in Customer group c by c.id into g select { g.id; n = count(let v = new_id() from o in Sale where pair(v) == (o.id > 0)) } }"
    )]
    [Arguments(
        "query q(a: Int?) { from c in Customer where c.id == a && count(let v = new_id() from o in Sale where pair(v) == (o.id > 0)) > c.id when a select { c.id } }"
    )]
    [Arguments(
        "query q() { from c in Customer select { c.id; n = c.id > 3 ? count(let v = new_id() from o in Sale where pair(v) == (o.id > 0)) : 0 } }"
    )]
    [Arguments(
        "query q() { from c in Customer where c.id > 3 || count(let v = new_id() from o in Sale where pair(v) == (o.id > 0)) > c.id select { c.id } }"
    )]
    [Arguments(
        "mutation m() { delete Sale s where any(let v = new_id() from o in Customer where o.id == s.id && pair(v) == (o.id > 0)) }"
    )]
    public async Task A_call_with_no_place_to_be_computed_once_is_ORM703(string unit)
    {
        var said = Said(unit);

        await Assert.That(said.Select(x => x.Id)).IsEquivalentTo(["ORM703"]);
        await Assert.That(said[0].At).StartsWith("let v").Or.StartsWith("v");
        await Assert.That(said[0].Message).Contains(Held);

        await Assert
            .That(said[0].Message)
            .Contains("Name it with a 'let' after the 'from' around, or pass it as a parameter");

        // The same with no call is written in its place.
        await Assert
            .That(Said(unit.Replace("new_id()", "1").Replace("pair(v)", "(v == 1)")))
            .IsEmpty();
    }

    // Neither key takes an aggregate, whatever it has.
    [Test]
    [Arguments(
        "from c in Customer group c by n = count(let v = new_id() from o in Sale where pair(v) == (o.id > 0)) into g select { k = 1 }",
        "ORM616"
    )]
    [Arguments(
        "from c in Customer order by c.id pick 1 per count(let v = new_id() from o in Sale where pair(v) == (o.id > 0)) select { c.id }",
        "ORM679"
    )]
    public async Task A_key_takes_no_query(string body, string id) =>
        await Assert.That(Said($"query q() {{ {body} }}").Select(x => x.Id)).Contains(id);

    // One computed step of the loop around has the rows, and each place reads them from it.
    [Test]
    [Arguments(
        "from c in Customer let rows = (from o in c.sales select { o.id; tag = new_id() }) select { c.id; rows; n = count(rows) }"
    )]
    [Arguments(
        "from c in Customer let rows = (from o in Sale select { o.id; tag = new_id() }) select { c.id; rows; again = rows }"
    )]
    [Arguments(
        "from c in Customer let rows = (from o in Sale order by o.id take 2 select { o.id; tag = new_id() }) select { c.id; rows; again = rows }"
    )]
    public async Task Rows_of_a_call_that_a_loop_reads_twice_are_computed_once_for_each_row(
        string body
    )
    {
        var unit = $"query q() {{ {body} }}";
        await Assert.That(Said(unit)).IsEmpty();

        var sql = Statements(unit).Single(x => x.Contains("array_agg(ROW("));
        await Assert.That(sql.Split("gen_random_uuid").Length - 1).IsEqualTo(1);
        await Assert.That(sql.Split("unnest(\"$rows\".\"rows\")").Length - 1).IsEqualTo(2);
        await Assert.That(sql).Contains("num_nulls(\"c\".\"id\") >= 0");
    }

    [Test]
    [Arguments(
        "query q() { from c in Customer group c by n = c.id into g let rows = (from o in Sale select { o.id; tag = new_id() }) select { g.n; rows; again = rows } }"
    )]
    [Arguments(
        "mutation m() { delete Sale s where any(let rows = (from o in Sale select { o.id; tag = new_id() }) from c in rows where c.id == s.id && count(rows) > 1) }"
    )]
    public async Task Rows_with_no_place_to_be_computed_once_are_ORM703(string unit)
    {
        var said = Said(unit);

        await Assert.That(said.Select(x => x.Id)).IsEquivalentTo(["ORM703"]);
        await Assert.That(said[0].Message).Contains("'rows' calls 'new_id'");
        await Assert.That(said[0].Message).Contains("Name the query before the main 'from'");
        await Assert.That(said[0].Message).Contains("or read 'rows' once");
    }

    // Nobody used the query as a source, so that is not what the message says, and it says it once.
    [Test]
    [Arguments("s.id; s.customer", "'customer'")]
    [Arguments("s.id; who = s.customer", "'who'")]
    public async Task Rows_that_are_not_of_values_alone_are_ORM703_where_they_are_held(
        string selected,
        string member
    )
    {
        var rows = $"let rows = (from s in Sale select {{ {selected}; tag = new_id() }})";

        var said = Said(
            $"query q() {{ {rows}; from c in Customer select {{ c.id; rows; again = rows }} }}"
        );

        await Assert.That(said.Select(x => x.Id)).IsEquivalentTo(["ORM703"]);
        await Assert.That(said[0].Message).Contains("'rows' calls 'new_id'");
        await Assert.That(said[0].Message).Contains(member);
        await Assert.That(said[0].Message).Contains("or read 'rows' once");

        // Read once, it is written where it is read.
        await Assert
            .That(Said($"query q() {{ from c in Customer {rows} select {{ c.id; rows }} }}"))
            .IsEmpty();
    }

    // The keys of the order leave rows equal, which two readings of the same rows could then give in two orders.
    [Test]
    public async Task Distinct_rows_that_are_held_have_an_order_of_every_column()
    {
        var sql = Statements(
                "query q() { let rows = (from s in Sale order by s.day select distinct { s.day; tag = new_id() }); from c in Customer select { c.id; rows; again = rows } }"
            )
            .First(x => x.Contains("array_agg("));

        await Assert.That(sql).Contains("\"day\" ASC, \"s\".\"tag\" ASC");
    }

    [Test]
    public async Task An_aggregate_before_from_is_none_of_the_rows_that_are_locked()
    {
        var unit =
            "query q() { let most = max(from s in Sale select s.id); from s in Sale where s.id < most lock s to delete select { s.id; most } }";

        await Assert.That(string.Join("\n", Said(unit))).IsEmpty();

        await Assert
            .That(Statements(unit))
            .Contains(x => x.EndsWith("FOR UPDATE OF \"s\"", System.StringComparison.Ordinal));
    }

    [Test]
    public async Task A_row_of_its_own_with_the_name_of_one_below_is_its_own() =>
        await Assert
            .That(
                Said(
                        "query q() { let n = sum(from s in Sale select count(s.amount)); from s in Sale select { s.id; n } }"
                    )
                    .Select(x => x.Id)
            )
            .DoesNotContain("ORM022");

    // Each is written wherever it is read, so they double.
    [Test]
    [Arguments(
        "query q(p: Int) { let v0 = p + p; LETS from s in Sale where s.id > v17 select { s.id } }"
    )]
    [Arguments("view Part { let v0 = 1 + 1; LETS from s in Sale select { s.id; v17 } }")]
    [Arguments(
        "view Part { let v0 = sum(from s in Sale select s.id); LETS from s in Sale select { s.id; v17 } }"
    )]
    [Arguments(
        "query q() { from c in Customer select { c.id; n = count(let v0 = c.id + 1 LETS from s in Sale where s.id > v17) } }"
    )]
    public async Task What_is_written_too_often_is_refused_before_it_is_written(string unit)
    {
        var lets = Enumerable.Range(1, 17).Select(x => $"let v{x} = v{x - 1} + v{x - 1}");
        var said = Said(unit.Replace("LETS", "\n" + string.Join("\n", lets) + "\n"));

        await Assert.That(said.Select(x => x.Id)).IsEquivalentTo(["ORM001"]);
        await Assert.That(said[0].Message).Contains("a query has at most 65536 parts");
    }

    [Test]
    public async Task What_is_wrong_in_rows_that_are_held_is_all_that_is_said() =>
        await Assert
            .That(
                Said(
                        "query q() { let rows = (from s in Sale where s.nothing == 1 select { s.id; tag = new_id() }); from c in Customer select { c.id; rows; again = rows; n = count(rows) } }"
                    )
                    .Select(x => (x.Id, x.At))
                    .Distinct()
            )
            .IsEquivalentTo([("ORM011", "nothing")]);

    [Test]
    [Arguments("view", "let t = session.tenant", "ORM688")]
    [Arguments("view", "let t = missing", "ORM012")]
    [Arguments("view", "let t = pair(new_id())", "ORM374")]
    [Arguments("@materialized view", "let t = now()", "ORM688")]
    public async Task What_a_view_refuses_is_refused_in_it_too(
        string view,
        string let,
        string id
    ) =>
        await Assert
            .That(
                Said($"{view} Part {{ {let}; from s in Sale select {{ s.id; t }} }}")
                    .Select(x => x.Id)
            )
            .IsEquivalentTo([id]);

    // A 'let' of a mutation stays a syntax error.
    [Test]
    public async Task A_mutation_has_none() =>
        await Assert
            .That(Said("mutation m() { let v = 1; delete Sale s where s.id == v }")[0].Id)
            .IsEqualTo("ORM001");

    [Test]
    public async Task Nothing_of_it_is_in_the_signature()
    {
        var generated = Generated(
            "stream query q(day: Date) { let batch = new_id(); from s in Sale where s.day == day select { s.id; batch } }"
        );

        await Assert.That(generated).Contains("DateOnly day,");
        await Assert.That(generated).Contains("Guid Batch");
        await Assert.That(generated).DoesNotContain("Guid batch,");
    }

    private static List<string> Statements(string units)
    {
        var generated = Generated(units);

        return [.. generated.Split('\n').Select(x => x.Trim()).Distinct()];
    }

    private static string Generated(string units)
    {
        var result = Run(units);

        return result.Diagnostics.Length > 0
            ? throw new System.InvalidOperationException(string.Join("\n", result.Diagnostics))
            : string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));
    }

    private static List<(string Id, string At, string Message)> Said(string units) =>
        [
            .. Run(units)
                .Diagnostics.Select(x =>
                    (
                        x.Id,
                        $"{Schema}\n\n{units}".Substring(
                            x.Location.SourceSpan.Start,
                            x.Location.SourceSpan.Length
                        ),
                        x.GetMessage(CultureInfo.InvariantCulture)
                    )
                ),
        ];

    private static GeneratorDriverRunResult Run(string units) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", $"{Schema}\n\n{units}"))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
