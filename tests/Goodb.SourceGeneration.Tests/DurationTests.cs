using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 126: an instant takes <c>seconds(n)</c>, <c>minutes(n)</c> and <c>hours(n)</c>.</summary>
public sealed class DurationTests
{
    [Test]
    public async Task The_mutation_of_the_issue_has_its_SQL()
    {
        var result = Run(
            "mutation extend(id: Int, by: Int) { update Lease l where l.id == id set { l.until = l.until + minutes(by) } }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains("\"until\" + make_interval(mins => $");
        await Assert.That(Text(result)).Contains("goodb_add_seconds(");
        await Assert.That(Text(result)).Contains(", 60 * (@p");
    }

    [Test]
    [Arguments(
        "l.until + seconds(30)",
        "\"l\".\"until\" + make_interval(secs => $1)",
        "goodb_add_seconds(\"l\".\"until\", @p1)"
    )]
    [Arguments(
        "l.until - seconds(n)",
        "\"l\".\"until\" - make_interval(secs => $1)",
        "goodb_add_seconds(\"l\".\"until\", - (@p1))"
    )]
    [Arguments(
        "l.local + minutes(l.few)",
        "\"l\".\"local\" + make_interval(mins => \"l\".\"few\")",
        "goodb_add_seconds(\"l\".\"local\", 60 * (\"l\".\"few\"))"
    )]
    [Arguments(
        "l.until - hours(n * 2)",
        "\"l\".\"until\" - make_interval(hours => CAST($1 * $2 AS integer))",
        "goodb_add_seconds(\"l\".\"until\", -3600 * (@p1 * @p2))"
    )]
    [Arguments(
        "at + hours(1) - std.minutes(5)",
        "CAST($1 AS timestamptz) + make_interval(hours => $2) - make_interval(mins => $3)",
        "goodb_add_seconds(goodb_add_seconds(@p1, 3600 * (@p2)), -60 * (@p3))"
    )]
    [Arguments(
        "now() - (seconds(30))",
        "now() - make_interval(secs => $1)",
        "goodb_add_seconds(strftime("
    )]
    [Arguments(
        "(l.until + hours(1)) in zone \"UTC\"",
        "((\"l\".\"until\" + make_interval(hours => $1)) AT TIME ZONE $2)",
        "goodb_in_zone((goodb_add_seconds("
    )]
    [Arguments(
        "datetime(day, \"00:00\", \"UTC\") + hours(9)",
        "AT TIME ZONE $2) + make_interval(hours => $3)",
        "goodb_add_seconds(goodb_instant("
    )]
    public async Task A_duration_moves_an_instant(string value, string postgres, string sqlite)
    {
        var result = Run(
            $"query read(n: Int, at: DateTime, day: Date) {{ from l in Lease select {{ value = {value} }} }}",
            allowUnused: true
        );

        await Assert.That(Messages(result)).IsEmpty();
        await Assert.That(Text(result)).Contains(postgres);
        await Assert.That(Text(result)).Contains(sqlite);
    }

    [Test]
    public async Task An_instant_that_a_let_moves_is_whole_in_a_zone()
    {
        var result = Run(
            "query read() { from l in Lease let ends = l.until + hours(1) select { value = ends in zone \"UTC\" } }"
        );

        await Assert.That(Messages(result)).IsEmpty();

        await Assert
            .That(Text(result))
            .Contains("((\"l\".\"until\" + make_interval(hours => $1)) AT TIME ZONE $2)");
    }

    [Test]
    [Arguments("l.until + seconds(1)", "global::System.DateTime Value")]
    [Arguments("l.until + seconds(l.some)", "global::System.DateTime? Value")]
    [Arguments("l.ended + seconds(1)", "global::System.DateTime? Value")]
    [Arguments("l.local - hours(l.few)", "global::System.DateTime Value")]
    public async Task The_result_is_an_instant_and_missing_where_a_side_is(
        string value,
        string member
    )
    {
        var result = Run($"query read() {{ from l in Lease select {{ value = {value} }} }}");

        await Assert.That(Messages(result)).IsEmpty();
        await Assert.That(Text(result)).Contains(member);
    }

    [Test]
    [Arguments("minutes(5)", "is a duration, which is no value by itself", "'at + minutes(5)'")]
    [Arguments("l.some == 1 ? minutes(5) : l.until", "no value by itself", "'at + minutes(5)'")]
    [Arguments("minutes(5) + l.until", "on the left", "'l.until + minutes(5)'")]
    [Arguments("minutes(5) - l.until", "not taken from a duration", "'l.until - minutes(5)'")]
    [Arguments("minutes(5) + seconds(3)", "two durations", "'at + minutes(5) + seconds(3)'")]
    [Arguments(
        "l.until + (minutes(5) + seconds(3))",
        "two durations",
        "'at + minutes(5) + seconds(3)'"
    )]
    [Arguments("minutes(5) * 2", "'*' does not take a duration", "'minutes(5 * 2)'")]
    [Arguments("l.until * minutes(5)", "'*' does not take a duration", "only added to")]
    [Arguments("l.day + hours(1)", "a Date has no time", "'l.day + 1'")]
    [Arguments("l.opens + hours(1)", "a Time and a duration", "compute it in C#")]
    [Arguments("l.some + hours(1)", "takes a duration beside a DateTime", "not a Int")]
    [Arguments("l.until + days(1)", "23 or 25 hours", "'datetime(day + 1, \"00:00\", zone)'")]
    [Arguments("l.until - std.days(1)", "23 or 25 hours", "'datetime(day + 1, \"00:00\", zone)'")]
    [Arguments("l.local + days(1)", "no 'days(…)'", "hours(24)")]
    [Arguments("l.day + days(3)", "number of days alone", "'l.day + 3'")]
    [Arguments("l.until + hours(l.many)", "an Int or a Short", "not a Long")]
    [Arguments("l.until + hours(1.5)", "an Int or a Short", "not a D")]
    [Arguments("l.until + hours(3000000000)", "an Int or a Short", "not a Long")]
    [Arguments("l.until + hours(l.tiny)", "an Int or a Short", "not a Byte")]
    [Arguments("l.until + hours()", "takes one argument", "hours(count")]
    [Arguments("l.until + 15", "only a Date takes days", "'l.until + minutes(15)'")]
    public async Task A_wrong_form_is_one_error_with_the_correction(
        string value,
        string reason,
        string advice
    )
    {
        var result = Run($"query read() {{ from l in Lease select {{ value = {value} }} }}");

        await Assert.That(result.Diagnostics.Length).IsEqualTo(1);

        var message = result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(result.Diagnostics[0].Id).IsEqualTo("ORM065");
        await Assert.That(message).Contains(reason);
        await Assert.That(message).Contains(advice);
    }

    [Test]
    [Arguments("l.until += minutes(by)", null)]
    [Arguments("l.until -= seconds(l.few)", null)]
    [Arguments("l.local += hours(1)", null)]
    [Arguments("l.some = minutes(5)", "no value by itself")]
    [Arguments("l.some += minutes(5)", "beside a DateTime")]
    [Arguments("l.until += minutes(5) + seconds(3)", "two durations")]
    [Arguments("l.until += days(1)", "23 or 25 hours")]
    [Arguments("l.until += 15", "'l.until + minutes(15)'")]
    [Arguments("l.until += l.many", "as an Int or a Short")]
    [Arguments("l.until -= 1.5", "as an Int or a Short")]
    public async Task A_member_is_moved_by_a_duration(string assignment, string? problem)
    {
        var result = Run(
            $"mutation move(id: Int, by: Int) {{ update Lease l where l.id == id && l.some != by set {{ {assignment} }} }}"
        );

        await Assert.That(Messages(result)).Contains(problem ?? string.Empty);
        await Assert.That(result.Diagnostics.Length).IsEqualTo(problem is null ? 0 : 1);
    }

    [Test]
    [Arguments("let wait = minutes(5) from l in Lease where l.until < now() select { l.id; wait }")]
    [Arguments("from l in Lease let wait = minutes(5) select { l.id; wait }")]
    [Arguments("from l in Lease order by minutes(5), l.id select { l.id }")]
    [Arguments("from l in Lease where l.until > minutes(5) select { l.id }")]
    public async Task A_duration_is_no_value_in_any_clause(string body)
    {
        var result = Run($"query read() {{ {body} }}");

        await Assert.That(Messages(result)).Contains("no value by itself");

        await Assert
            .That(result.Diagnostics.Select(x => x.Id).Distinct())
            .IsEquivalentTo(["ORM065"]);
    }

    [Test]
    public async Task A_function_of_the_module_wins_and_std_is_that_of_the_language()
    {
        var result = Run(
            """
            function minutes(n: Int): Int = "abs"
            query read() { from l in Lease select { own = minutes(5); value = l.until + std.minutes(7) } }
            """
        );

        await Assert.That(Messages(result)).IsEmpty();
        await Assert.That(Text(result)).Contains("\"abs\"($1)");
        await Assert.That(Text(result)).Contains("make_interval(mins => $2)");

        var refused = Run(
            """
            function minutes(n: Int): Int = "abs"
            query read() { from l in Lease select { value = l.until + minutes(5) } }
            """
        );

        await Assert.That(refused.Diagnostics.Single().Id).IsEqualTo("ORM065");
        await Assert.That(Messages(refused)).Contains("days, hours or seconds");
    }

    [Test]
    public async Task A_function_days_of_the_module_is_its_own()
    {
        var result = Run(
            """
            @pure function days(n: Int): Int = "abs"
            function later(day: Date): Date { day + days(1) }
            extension Lease { after { this.day + days(1) } }
            entity Plan { id: Int @primary; day: Date; rules { index(next) } }
            extension Plan { next { this.day + days(1) } }
            query read() { from l in Lease select { value = l.day + days(1); other = later(l.day) } }
            """
        );

        await Assert.That(Messages(result)).IsEmpty();
    }

    [Test]
    [Arguments("check(until + seconds(30) > starts)", "")]
    [Arguments("check(local - std.hours(1) > \"2026-01-01T00:00:00\" && until > starts)", "")]
    [Arguments("@check(until + seconds(30) > \"2026-01-01T00:00:00Z\")", "")]
    [Arguments("check(until + 15 > starts)", "ORM132")]
    [Arguments("check(until + days(1) > starts)", "ORM374")]
    [Arguments("check(minutes(5) + until > starts)", "ORM132")]
    [Arguments("check(until > starts && until > minutes(5))", "ORM132")]
    [Arguments("check(until > starts && until > now() - minutes(5))", "ORM132")]
    [Arguments("index(until, where: until + seconds(30) > starts)", "ORM374")]
    public async Task A_check_takes_it_and_the_condition_of_an_index_does_not(
        string rule,
        string id
    )
    {
        var isOnMember = rule.StartsWith('@');

        var result = Run(
            $"entity Visit {{ id: Int @primary; starts: DateTime; local: LocalDateTime; until: DateTime {(isOnMember ? rule : "")}; rules {{ {(isOnMember ? "index(starts, id)" : rule)} }} }}"
        );

        await Assert.That(string.Join(' ', result.Diagnostics.Select(x => x.Id))).IsEqualTo(id);
    }

    [Test]
    public async Task What_a_schema_holds_never_changes_to_PostgreSql()
    {
        var result = Run(
            """
            extension Visit { ends { this.starts + minutes(this.length) } shown { this.local + hours(1) } }
            entity Visit {
              id: Int @primary; starts: DateTime; local: LocalDateTime; length: Int
              rules { index(ends); index(shown); check(starts + seconds(length) > "2000-01-01T00:00:00Z") }
            }
            query ending(at: DateTime) { from v in Visit where v.ends < at select { v.id } }
            """
        );

        await Assert.That(Messages(result)).IsEmpty();

        await Assert
            .That(Text(result))
            .Contains(
                "(((\"v\".\"starts\") AT TIME ZONE 'UTC' + make_interval(mins => \"v\".\"length\")) AT TIME ZONE 'UTC')"
            );
    }

    [Test]
    [Arguments("this.closed ?? this.starts", "COALESCE")]
    [Arguments("this.length > 3 ? this.starts : this.wait_until", "CASE WHEN")]
    public async Task What_is_moved_may_be_a_fallback_or_a_choice(string begins, string sql)
    {
        foreach (var kept in new[] { string.Empty, " @stored" })
        {
            var result = Run(
                $$"""
                extension Visit {
                  begins { {{begins}} }
                  ends{{kept}} { this.begins + minutes(this.length) }
                  before { this.begins - std.hours(1) }
                }
                entity Visit {
                  id: Int @primary; starts: DateTime; closed: DateTime?; wait_until: DateTime; length: Int
                  rules { index(ends); index(before) }
                }
                query ending(at: DateTime) { from v in Visit where v.ends < at select { v.id } }
                """
            );

            await Assert.That(Messages(result)).IsEmpty();
            await Assert.That(Text(result)).Contains(sql);
        }
    }

    [Test]
    [Arguments("Int", "minutes", "Int")]
    [Arguments("Short", "hours", "Short")]
    [Arguments("Wait", "seconds", "Int")]
    public async Task A_member_of_a_number_does_not_have_the_name_of_a_duration(
        string type,
        string name,
        string taken
    )
    {
        var result = Run(
            $$"""
            scalar Wait extending Int
            extension {{type}} { {{name}} { this / 60 } in_{{name}} { this / 60 } }
            extension Lease { {{name}} { this.few / 60 } }
            """
        );

        await Assert
            .That(Messages(result))
            .IsEqualTo(
                $"ORM371 '{type}.{name}' cannot be the name of a computed member: '{name}(…)' is a function of the language that takes one {taken}, and a name is never both a function and a member; give the member another name"
            );
    }

    // As deep as it is long, and the compiler has little room for it.
    [Test]
    public async Task A_long_chain_of_durations_is_read()
    {
        var chain = string.Concat(Enumerable.Repeat(" + seconds(1)", 200));

        var result = Run($"query read() {{ from l in Lease select {{ value = l.until{chain} }} }}");

        await Assert.That(Messages(result)).IsEmpty();
    }

    private static string Messages(GeneratorDriverRunResult result) =>
        string.Join(
            '\n',
            result.Diagnostics.Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}")
        );

    private static string Text(GeneratorDriverRunResult result) =>
        string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

    private static GeneratorDriverRunResult Run(string units, bool allowUnused = false) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    $$"""
                    module app

                    entity Lease {
                      id: Int @primary
                      until: DateTime
                      ended: DateTime?
                      local: LocalDateTime
                      day: Date
                      opens: Time
                      some: Int?
                      few: Short
                      tiny: Byte
                      many: Long
                    }

                    {{units}}
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
