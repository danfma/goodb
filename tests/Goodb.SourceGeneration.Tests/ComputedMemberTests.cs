using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 106: a member that an <c>extension</c> computes of a value, written where it is read.</summary>
public sealed class ComputedMemberTests
{
    private const string Schema = """
        module app

        scalar Email extending String
        scalar Cents extending Int

        entity Sale {
          id: Int @primary
          count: Int
          cents: Cents
          total: Decimal
          ratio: Double
          name: String
          email: Email
          note: String?
          day: Date
          due: Date?
          at: LocalDateTime
          customer: Customer
        }

        entity Customer { id: Int @primary; name: String; born: Date?; quarter: Int }

        function new_name(): String = "new_name"
        function week_of(value: Date): Int = "week_of"

        extension Date {
          quarter: Int { (this.month + 2) / 3 }
          label { this.year > 2000 ? "new" : "old" }
          week { week_of(this) }
          next_quarter { this.quarter + 1 }
        }

        extension Int {
          less { this - 1 }
          half { this / 2 }
        }

        extension String {
          is_long: Bool { length(this) > 3 }
          twice { this + "/" + this }
          size { length(this) > 0 ? "yes" : "no" }
        }

        extension Email {
          is_ours { ends_with(this, "@goodb.dev") }
        }

        """;

    private const string Quarter = "(CAST(extract(month FROM \"s\".\"day\") AS integer) + 2) / 3";

    [Test]
    public async Task The_body_is_written_where_the_member_is_read()
    {
        var sql = Sql("where s.day.quarter == 2 select { s.id; s.day.quarter }");

        await Assert.That(sql).Contains(Quarter);
        await Assert.That(sql).Contains("WHERE (" + Quarter + ") = $1");
    }

    // The rows are held once (107), or each place would have others.
    [Test]
    [Arguments("s.id.mark")]
    [Arguments("s.id.marked_again")]
    [Arguments("mark_of(s.id)")]
    [Arguments("(s.id + 1).mark")]
    public async Task Rows_that_are_read_twice_are_computed_once_where_a_member_calls_the_database(
        string value
    )
    {
        var sql = Sql(
            GeneratedOutput.Run(
                Schema
                    + $$"""
                    function chance(): Double = "random"
                    function mark_of(value: Int) { value.marked_again }

                    extension Int {
                      mark: Double { this * chance() }
                      marked_again { let marked = this.mark; marked + 1.0 }
                    }

                    query q() {
                      let rows = (from s in Sale select { s.id; m = {{value}} })
                      from e in rows also rows
                      select { e.id; e.m }
                    }
                    """
            )
        );

        await Assert.That(sql).Contains("AS MATERIALIZED");
        await Assert.That(Count(sql, "\"random\"()")).IsEqualTo(1);
    }

    // What calls '@pure' functions alone is the same in each place (111), as for a call that is written by hand.
    [Test]
    [Arguments("s.id.sized", "size(s.id)")]
    [Arguments("s.id.sized_again", "sized_of(s.id)")]
    [Arguments("s.id.sized.sized_again", "sized_of(size(s.id))")]
    public async Task Rows_that_are_read_twice_are_written_twice_where_a_member_calls_pure_functions(
        string member,
        string call
    )
    {
        string UnitWith(string value) =>
            UnitsOf(
                GeneratedOutput.Run(
                    Schema
                        + $$"""
                        @pure function size(value: Int): Int = "abs"
                        function sized_of(value: Int) { let sized = size(value); sized - value }

                        extension Int {
                          sized { size(this) }
                          sized_again { let sized = this.sized; sized - this }
                        }

                        query q() {
                          let rows = (from s in Sale select { s.id; m = {{value}} })
                          from e in rows also rows
                          select e
                        }
                        """
                )
            );

        var units = UnitWith(member);

        await Assert.That(units).DoesNotContain("MATERIALIZED");
        await Assert.That(units).Contains("\"abs\"(");
        await Assert.That(units).IsEqualTo(UnitWith(call));
    }

    [Test]
    [Arguments("s.id.sized + s.id.mark")]
    [Arguments("s.id.mark.sized")]
    [Arguments("s.id.sized.mark")]
    public async Task One_that_also_calls_another_function_has_its_rows_held(string value)
    {
        var sql = Sql(
            GeneratedOutput.Run(
                Schema
                    + $$"""
                    @pure function size(value: Int): Int = "abs"
                    function next(value: Int): Int = "next"
                    extension Int { sized { size(this) } mark { next(this) } }

                    query q() {
                      let rows = (from s in Sale select { s.id; m = {{value}} })
                      from e in rows also rows
                      select e
                    }
                    """
            )
        );

        await Assert.That(sql).Contains("AS MATERIALIZED");
        await Assert.That(Count(sql, "\"next\"(")).IsEqualTo(1);
    }

    // A mutation has no place where a value is computed once.
    [Test]
    public async Task A_value_that_a_member_reads_twice_needs_no_place_where_it_is_pure()
    {
        const string rest = """
            function size(value: Int): Int = "abs"
            extension Int { sized { size(this) } squared { this * this } }
            mutation m() { update Sale s where s.id == 1 set { s.count = s.count.sized.squared } }
            """;

        var impure = GeneratedOutput.Run(Schema + rest);

        await Assert.That(GeneratedOutput.Ids(impure)).IsEquivalentTo(["ORM703"]);

        await Assert
            .That(impure.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("write '@pure' before 'function size'");

        await Assert
            .That(GeneratedOutput.Ids(GeneratedOutput.Run(Schema + "@pure " + rest)))
            .IsEmpty();
    }

    // A column, a field of a query or a 'let' of a row with the name of a member that calls the database is no such member.
    [Test]
    [Arguments(
        "query q() { from s in Sale select { s.id; rows = (from i in Item let twice = i.mark where twice > 1.0 || twice < 0.0 select { i.id; twice }) } }"
    )]
    [Arguments(
        "query q() { let rows = (from i in Item select { i.id; m = i.mark }) from e in rows also rows select { e.id; e.m } }"
    )]
    [Arguments(
        "query q() { let rows = (from i in Item select { i.id; m = i.parent.mark }) from e in rows also rows select { e.id; e.m } }"
    )]
    [Arguments(
        "query q() { let rows = (from i in Item let of_it = i.parent.mark select { i.id; m = of_it + 1.0 }) from e in rows also rows select { e.id; e.m } }"
    )]
    [Arguments(
        "query q() { let named = (from i in Item select { i.id; i.mark }); let rows = (from n in named select { n.id; m = n.mark }) from e in rows also rows select { e.id; e.m } }"
    )]
    [Arguments(
        "query q() { from s in Sale let rows = (from i in Item where i.id == s.id && i.mark > 1.0 select i) where any(rows) select { s.id; n = count(rows) } }"
    )]
    [Arguments(
        "query q() { from s in Sale group s by n = s.count into g let rows = (from i in Item select { i.id; m = i.mark }) select { g.n; rows; again = rows } }"
    )]
    [Arguments(
        "mutation m() { delete Sale s where any(from c in Item let rows = (from i in Item select { i.id; m = i.mark }) where c.id == s.id && count(rows) > c.id - 1 && count(rows) > c.id - 2) }"
    )]
    public async Task A_column_with_the_name_of_a_member_changes_nothing_of_a_unit(string unit)
    {
        const string Item = """
            entity Item { id: Int @primary; mark: Double; parent: Item }
            function chance(): Double = "random"

            """;

        var with = GeneratedOutput.Run(
            Schema + Item + "extension Int { mark: Double { this * this * chance() } }\n" + unit
        );

        var without = GeneratedOutput.Run(Schema + Item + unit);

        await Assert.That(GeneratedOutput.Ids(without)).IsEmpty();
        await Assert.That(GeneratedOutput.Ids(with)).IsEmpty();
        await Assert.That(UnitsOf(with)).IsEqualTo(UnitsOf(without));
    }

    // The same units where the name is the one of the member, which has to be computed once or refused.
    [Test]
    [Arguments(
        "query q() { from s in Sale group s by n = s.count into g let rows = (from i in Sale select { i.id; m = i.count.mark }) select { g.n; rows; again = rows } }"
    )]
    [Arguments(
        "mutation m() { delete Sale s where any(let rows = (from i in Sale select { i.id; m = i.count.mark }) from c in rows where c.id == s.id && count(rows) > 1) }"
    )]
    public async Task Rows_with_no_place_to_be_computed_once_name_the_member(string unit)
    {
        var result = GeneratedOutput.Run(
            Schema
                + "function chance(): Double = \"random\"\nextension Int { mark: Double { this * chance() } }\n"
                + unit
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM703"]);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'rows' reads 'mark', which may give another value each time")
            .And.Contains("write '@pure' before 'function chance'");
    }

    // What a member writes twice is read twice, of a 'let' as of the rows that are inside of it (107).
    [Test]
    [Arguments(
        "let most = max(from r in rows select r.m) from s in Sale select { s.id; n = most.twice }"
    )]
    [Arguments("from s in Sale select { s.id; n = max(from r in rows select r.m)?.twice }")]
    [Arguments(
        "from s in Sale let most = max(from r in rows select r.m) select { s.id; n = most?.twice }"
    )]
    public async Task What_a_member_reads_twice_is_computed_once(string rest)
    {
        var sql = Sql(
            GeneratedOutput.Run(
                Schema
                    + $$"""
                    function chance(): Double = "random"
                    extension Double { twice { this + this } }
                    query q() { let rows = (from i in Sale select { i.id; m = i.ratio * chance() }); {{rest}} }
                    """
            )
        );

        await Assert.That(Count(sql, "\"random\"()")).IsEqualTo(1);
    }

    // Where a value has no place of its own, a 'let' gives it one, as it does for a call (103).
    [Test]
    [Arguments("select { s.id; rows = (from i in Sale let n = {0} select { i.id; v = {1} }) }")]
    [Arguments("select { s.id; v = sum(from i in Sale let n = {0} select {1}) }")]
    [Arguments("let n = {0} where {1} == asked when asked select { s.id }")]
    public async Task A_let_that_a_member_reads_twice_is_computed_once_as_for_a_call(string clauses)
    {
        const string count = "count(from x in Sale where x.count == s.count)";
        const string functions = "function squared_of(it: Int) { it * it }\n";
        const string members = "extension Int { squared { this * this } }\n";

        var unit = $"query q(asked: Int?) {{ from s in Sale {clauses.Replace("{0}", count)} }}";

        var computed = GeneratedOutput.Run(
            Schema + functions + members + unit.Replace("{1}", "n.squared")
        );

        var called = GeneratedOutput.Run(
            Schema + functions + members + unit.Replace("{1}", "squared_of(n)")
        );

        await Assert.That(GeneratedOutput.Ids(called)).IsEmpty();
        await Assert.That(GeneratedOutput.Ids(computed)).IsEmpty();
        await Assert.That(UnitsOf(computed)).IsEqualTo(UnitsOf(called));
    }

    // 'mark' is found once 'squared' has a value, and it decides that the rows are held.
    [Test]
    public async Task A_member_that_is_found_after_another_one_holds_the_rows_too()
    {
        var sql = Sql(
            GeneratedOutput.Run(
                Schema
                    + """
                    function chance(): Double = "random"
                    extension Int { squared { this * this } mark: Double { this * chance() } }

                    query q() {
                      let rows = (
                        from s in Sale
                        let n = count(from x in Sale where x.count == s.count)
                        select { s.id; m = n.squared.mark }
                      )
                      from e in rows also rows
                      select { e.id; e.m }
                    }
                    """
            )
        );

        await Assert.That(sql).Contains("AS MATERIALIZED");
        await Assert.That(Count(sql, "\"random\"()")).IsEqualTo(1);
    }

    [Test]
    public async Task A_literal_of_the_body_is_written_and_one_of_the_unit_is_sent()
    {
        var sql = Sql("where s.count.less == 7 select { v = s.count.half * 5 }");

        await Assert.That(sql).Contains("\"s\".\"count\" - 1) = $");
        await Assert.That(sql).Contains("(\"s\".\"count\" / 2) * $");
    }

    [Test]
    [Arguments("select { s.id; v = s.day.quarter * 2 }")]
    [Arguments("where s.day.quarter > 1 select s")]
    [Arguments("order by s.day.quarter select s")]
    [Arguments("let q = s.day.quarter where q > 1 select { s.id; q }")]
    [Arguments("let d = s.day select { s.id; d.quarter }")]
    [Arguments("select { s.day.quarter.less }")]
    [Arguments("select { s.day.next_quarter }")]
    [Arguments("select { v = (s.count + 1).half }")]
    [Arguments("select { v = s.at.date.quarter }")]
    [Arguments("select { s.email.is_ours; s.email.is_long; s.cents.half }")]
    [Arguments("select { s.customer.born?.quarter }")]
    [Arguments("select { mine = s.customer.quarter }")]
    [Arguments("join c in Customer on c.id == s.count.half select { s.id; c.name }")]
    [Arguments("group s by s.day.quarter into g select { g.quarter; n = count(g) }")]
    [Arguments("select { v = max(from o in Sale select o.day.quarter) }")]
    [Arguments("where s.id == asked.quarter select s")]
    public async Task It_is_read_where_a_function_with_a_body_is_called(string clauses)
    {
        await Assert.That(Reported(Query(clauses))).IsEmpty();
    }

    // The reference is a row, and not the 'Int' of its key.
    [Test]
    [Arguments("select { v = s.customer.half }")]
    [Arguments("where s.customer.half == 1 select s")]
    [Arguments("let c = s.customer select { v = c.half }")]
    public async Task A_reference_has_no_member_of_the_type_of_its_key(string clauses)
    {
        await Assert.That(Reported(Query(clauses))).IsNotEmpty();
    }

    [Test]
    public async Task It_is_read_in_a_mutation()
    {
        await Assert
            .That(
                Reported(
                    "mutation m(day: Date) { update Sale s where s.day.quarter == 1 set { s.count = day.quarter } }"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task A_member_of_a_missing_value_is_missing()
    {
        var sql = Sql("select { q = s.due?.quarter; n = s.note?.size; w = s.due?.week }");

        // Arithmetic is missing where the value is, and a condition and a call of the database may not be.
        await Assert
            .That(sql)
            .Contains("(CAST(extract(month FROM \"s\".\"due\") AS integer) + 2) / 3");

        await Assert.That(sql).Contains("CASE WHEN \"s\".\"note\" IS NOT NULL THEN CASE WHEN");
        await Assert.That(sql).Contains("CASE WHEN \"s\".\"due\" IS NOT NULL THEN \"week_of\"");
    }

    // The instant of a place is missing where the day, the time or the zone is, on both databases.
    [Test]
    public async Task The_instant_of_a_missing_day_needs_no_guard()
    {
        var sql = Sql(
            GeneratedOutput.Run(
                Schema
                    + "extension Date { starts { datetime(this, \"00:00\", \"America/Sao_Paulo\") } }\n"
                    + Query("select { s.id; v = s.due?.starts }")
            )
        );

        await Assert.That(sql).Contains("AT TIME ZONE");
        await Assert.That(sql).DoesNotContain("IS NOT NULL");
    }

    [Test]
    public async Task A_value_that_is_there_has_no_guard()
    {
        await Assert
            .That(Sql("select { n = s.name.size; w = s.day.week }"))
            .DoesNotContain("IS NOT NULL");
    }

    [Test]
    public async Task What_may_change_and_is_read_twice_is_computed_once()
    {
        var sql = Sql("select { v = (new_name() + \"x\").twice }");

        await Assert.That(Count(sql, "\"new_name\"(")).IsEqualTo(1);

        sql = Sql("let n = new_name() select { v = n.twice }");

        await Assert.That(Count(sql, "\"new_name\"(")).IsEqualTo(1);
    }

    [Test]
    public async Task What_may_change_is_refused_where_it_cannot_be_computed_once()
    {
        var result = GeneratedOutput.Run(
            Schema
                + "mutation m() { update Sale s where s.id == 1 set { s.name = new_name().twice } }"
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM703"]);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .StartsWith("'twice' reads 'this' more than once, and this value may be another one");
    }

    [Test]
    [Arguments("extension Date { a { this.b } b { this.a } }")]
    [Arguments("extension Date { a { f(this) } } function f(x: Date) { x.a }")]
    [Arguments("extension Date { a { this.a } }")]
    [Arguments("extension Int { a { (this + 1).b } b { (this + 1).a } }")]
    public async Task A_circle_is_refused_once(string text)
    {
        await Assert.That(Reported(text)).IsEquivalentTo(["ORM701"]);
    }

    [Test]
    public async Task Members_of_one_name_on_two_types_are_no_circle()
    {
        await Assert
            .That(
                Reported(
                    "extension Date { tag { this.month.tag } } extension Int { tag { this.letter.tag } letter { \"n\" } } extension String { tag { length(this) } }"
                )
            )
            .IsEmpty();
    }

    [Test]
    [Arguments("extension Date { a { from s in Sale select s } }")]
    [Arguments("extension Date { a { max(this) } }")]
    [Arguments("extension Date { a { session.tenant } }")]
    public async Task A_body_only_computes(string text)
    {
        await Assert.That(Reported(text)).IsEquivalentTo(["ORM700"]);
    }

    [Test]
    public async Task A_body_of_another_type_is_refused()
    {
        await Assert
            .That(Reported("extension Date { a: String { this.month } }"))
            .IsEquivalentTo(["ORM702"]);
    }

    [Test]
    [Arguments("extension Date { quarter { 1 } }", 2)]
    [Arguments("extension Date { a { 1 } a { 2 } }", 2)]
    [Arguments("extension Email { is_long { true } }", 2)]
    [Arguments("extension Date { year { 1 } }", 1)]
    [Arguments("extension String { length { 1 } }", 1)]
    [Arguments("extension Email { lower { this } }", 1)]
    [Arguments("extension Date { week_of { 1 } }", 1)]
    [Arguments("extension Int { old { 1 } } function old(x: Int) { x }", 1)]
    public async Task A_name_that_is_taken_is_refused(string text, int times)
    {
        await Assert
            .That(Reported(text))
            .IsEquivalentTo(Enumerable.Repeat("ORM371", times).ToArray());
    }

    [Test]
    [Arguments("extension Nothing { a { 1 } }", "ORM370")]
    [Arguments("record Line { id: Int } extension Line { a { 1 } }", "ORM370")]
    [Arguments("extension Set<String> { a { 1 } }", "ORM370")]
    [Arguments("extension Sale { a { 1 } }", "ORM140")]
    public async Task A_type_that_takes_none_is_refused(string text, string code)
    {
        await Assert.That(Reported(text)).IsEquivalentTo([code]);
    }

    [Test]
    public async Task A_member_takes_no_parameters()
    {
        await Assert
            .That(Reported("extension Date { plus(days: Int): Int { 1 } }"))
            .IsEquivalentTo(["ORM370"]);
    }

    [Test]
    public async Task What_is_tested_for_null_is_not_told_by_a_name_of_another_type()
    {
        const string query =
            "query q() { from s in Sale where (s.day ?? s.day).year is null select s.id }";

        var extended = Reported("extension Int { year { this + this } }" + query);

        await Assert.That(extended).IsNotEmpty();
        await Assert.That(extended).IsEquivalentTo(Reported(query));
    }

    [Test]
    public async Task A_member_that_reads_another_is_told_once_in_a_view()
    {
        await Assert
            .That(Reported("view V { from s in Sale select { s.id; s.day.next_quarter } }"))
            .IsEquivalentTo(["ORM374"]);
    }

    [Test]
    public async Task A_scalar_whose_name_two_modules_have_is_not_extended()
    {
        var result = GeneratedOutput.Run(
            (
                "one.goql",
                "module one\nscalar Code extending String\nextension Code { short { this } }"
            ),
            ("two.goql", "module two\nscalar Code extending String")
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM370"]);
    }

    [Test]
    public async Task What_a_row_has_by_the_name_of_a_member_is_read_as_before()
    {
        const string query =
            "query q() { from s in Sale where s.note is null select { s.id; s.note } }";

        var with = Sql(
            GeneratedOutput.Run(Schema + "extension Int { note { this + this } }" + query)
        );

        await Assert.That(with).IsEqualTo(Sql(GeneratedOutput.Run(Schema + query)));
    }

    [Test]
    public async Task A_parameter_of_a_function_is_of_no_scalar()
    {
        await Assert
            .That(Reported("function f(value: Email) { value.is_ours }"))
            .IsEquivalentTo(["ORM370"]);
    }

    [Test]
    public async Task A_view_reads_none()
    {
        await Assert
            .That(Reported("view V { from s in Sale select { s.id; s.day.quarter } }"))
            .IsEquivalentTo(["ORM374"]);
    }

    [Test]
    [Arguments("check(d.quarter > id)")]
    [Arguments("postgres::policy(d.quarter > session.limit)")]
    [Arguments("index(d, where: d.quarter > 1)")]
    public async Task A_rule_of_an_entity_reads_none(string rule)
    {
        var problems = GeneratedOutput
            .Run(
                Schema
                    + "session limit: Int\n"
                    + $"entity T {{ id: Int @primary; d: Date; rules {{ {rule} }} }}"
            )
            .Diagnostics;

        await Assert.That(problems).IsNotEmpty();

        await Assert
            .That(
                problems.All(x =>
                    x.GetMessage(CultureInfo.InvariantCulture).Contains("an 'extension' computes")
                )
            )
            .IsTrue();
    }

    [Test]
    [Arguments("mutation m(id: Int) { update Sale s where s.id == id set { s.day.quarter = 3 } }")]
    [Arguments("mutation m(id: Int) { insert Sale s { s.id = id; s.day.quarter = 3 } }")]
    public async Task It_is_not_written(string mutation)
    {
        await Assert.That(Reported(mutation)).Contains("ORM636");
    }

    [Test]
    [Arguments("from s in Sale select { s.id; q = s.due.{0} }")]
    [Arguments("from s in Sale where s.due.{0} > 1 select { s.id }")]
    [Arguments("from s in Sale select { s.id; q = s.customer.born.{0} }")]
    [Arguments("from s in Sale select { s.id; q = s.day?.{0} }")]
    public async Task It_asks_for_what_a_member_of_the_language_does(string query)
    {
        var ofTheLanguage = Reported($"query q() {{ {query.Replace("{0}", "month")} }}");
        var computed = Reported($"query q() {{ {query.Replace("{0}", "quarter")} }}");

        await Assert.That(computed).IsEquivalentTo(ofTheLanguage);
    }

    [Test]
    public async Task It_serves_the_whole_project()
    {
        var result = GeneratedOutput.Run(
            ("schema/app.goql", Schema),
            (
                "schema/other.goql",
                """
                module other

                entity Visit { id: Int @primary; day: Date }

                query visits() { from v in Visit select { v.id; v.day.quarter; v.day.week } }
                """
            )
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEmpty();
    }

    [Test]
    public async Task A_chain_that_is_too_long_is_refused_once()
    {
        var members = string.Join(
            "\n",
            Enumerable.Range(1, 60).Select(i => $"  g{i} {{ this.g{i - 1} }}").Reverse()
        );

        await Assert
            .That(Reported($"extension Int {{\n{members}\n  g0 {{ this + 1 }}\n}}"))
            .IsEquivalentTo(["ORM704"]);
    }

    private static string Query(string clauses) =>
        $"query q({(clauses.Contains("asked") ? "asked: Date" : "")}) {{ from s in Sale {clauses} }}";

    private static string[] Reported(string text) =>
        [.. GeneratedOutput.Ids(GeneratedOutput.Run(Schema + text))];

    private static string Sql(string clauses) => Sql(GeneratedOutput.Run(Schema + Query(clauses)));

    private static string Sql(GeneratorDriverRunResult result) =>
        string.Join(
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

    private static string UnitsOf(GeneratorDriverRunResult result) =>
        string.Join(
            "\n",
            result
                .Results.Single()
                .GeneratedSources.Where(x => x.HintName.Contains("PostgreSql"))
                .Select(x => x.SourceText.ToString())
        );

    private static int Count(string text, string part) =>
        (text.Length - text.Replace(part, string.Empty).Length) / part.Length;
}
