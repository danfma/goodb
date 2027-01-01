using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 117: a <c>Date</c> takes days, and two of them have a number of days between.</summary>
public sealed class DateDaysTests
{
    [Test]
    public async Task A_day_later_and_the_days_between_have_the_SQL_of_the_specification()
    {
        var result = Run(
            """
            query of_day(day: Date, n: Int, tz: String) {
              from b in Booking
              where b.starts < datetime(day + n, "00:00", tz)
              select { b.id; nights = b.last_day - b.first_day }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        await Assert
            .That(Text(result))
            .Contains(
                "((CAST($1 AS date) + CAST($2 AS integer) + TIME '00:00:00') AT TIME ZONE $3)"
            );

        await Assert
            .That(Text(result))
            .Contains("goodb_instant(goodb_add_days(@p1, @p2), '00:00:00', @p3)");

        await Assert
            .That(Text(result))
            .Contains("SELECT \"b\".\"id\", \"b\".\"last_day\" - \"b\".\"first_day\" FROM");

        await Assert
            .That(Text(result))
            .Contains("goodb_days_between(\"b\".\"last_day\", \"b\".\"first_day\")");
    }

    [Test]
    [Arguments("", "b.first_day + 1", "\"b\".\"first_day\" + CAST($1 AS integer)")]
    [Arguments("n: Int", "b.first_day - n", "\"b\".\"first_day\" - CAST($1 AS integer)")]
    [Arguments(
        "",
        "b.first_day + 1 - 2",
        "\"b\".\"first_day\" + CAST($1 AS integer) - CAST($2 AS integer)"
    )]
    [Arguments(
        "",
        "b.last_day - (b.first_day + 1)",
        "\"b\".\"last_day\" - (\"b\".\"first_day\" + CAST($1 AS integer))"
    )]
    [Arguments(
        "",
        "b.first_day + 1 > b.first_day",
        "\"b\".\"first_day\" + CAST($1 AS integer) > \"b\".\"first_day\""
    )]
    public async Task On_PostgreSql_nothing_comes_after_the_number_of_days(
        string parameters,
        string value,
        string expected
    )
    {
        var result = Run(
            $"query read({parameters}) {{ from b in Booking select {{ value = {value} }} }}"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains("SELECT " + expected + " FROM");
    }

    [Test]
    [Arguments("b.first_day + 1", "global::System.DateOnly Value")]
    [Arguments("b.first_day - b.few", "global::System.DateOnly Value")]
    [Arguments("b.first_day + b.some", "global::System.DateOnly? Value")]
    [Arguments("b.last_day + 1", "global::System.DateOnly? Value")]
    [Arguments("b.first_day - b.first_day", "int Value")]
    [Arguments("b.last_day - b.first_day", "int? Value")]
    [Arguments("b.first_day - \"2026-01-01\"", "int Value")]
    [Arguments("\"2026-01-01\" - b.first_day", "int Value")]
    [Arguments("(b.first_day + 1) - b.first_day + b.many", "long Value")]
    public async Task The_result_is_a_date_or_a_number_and_missing_where_a_side_is(
        string value,
        string member
    )
    {
        var result = Run($"query read() {{ from b in Booking select {{ value = {value} }} }}");

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains(member);
    }

    [Test]
    [Arguments("b.starts + 1", "+", "days, hours or seconds", "'(b.starts in zone tz).date + 1'")]
    [Arguments("b.local + 1", "+", "days, hours or seconds", "'b.local.date + 1'")]
    [Arguments("b.opens + 1", "+", "days, hours or seconds", "compute it in C#")]
    [Arguments("1 + b.first_day", "+", "on the left", "'b.first_day + 1'")]
    [Arguments("1 - b.first_day", "-", "not taken from a number", "'b.first_day - 1'")]
    [Arguments("b.first_day + b.many", "+", "an Int or a Short", "not a Long")]
    [Arguments("b.first_day + 3000000000", "+", "an Int or a Short", "not a Long")]
    [Arguments("b.first_day + b.price", "+", "an Int or a Short", "not a Decimal")]
    [Arguments("b.first_day - 1.5", "-", "an Int or a Short", "not a D")]
    [Arguments("b.first_day + b.tiny", "+", "an Int or a Short", "not a Byte")]
    [Arguments("b.first_day + b.first_day", "+", "two Date", "'b.first_day - b.first_day'")]
    [Arguments("b.first_day * 2", "*", "takes '+' and '-'", "another Date")]
    [Arguments("b.first_day / b.first_day", "/", "takes '+' and '-'", "another Date")]
    [Arguments(
        "b.starts - b.starts",
        "-",
        "days, hours or seconds",
        "'(b.starts in zone tz).date - (b.starts in zone tz).date'"
    )]
    [Arguments(
        "b.local - b.first_day",
        "-",
        "days, hours or seconds",
        "'b.local.date - b.first_day'"
    )]
    [Arguments("b.starts + b.opens", "+", "does not take a DateTime and a Time", "a Time")]
    [Arguments("b.first_day + b.name", "+", "takes two numbers", "a String")]
    public async Task A_wrong_form_is_one_error_at_the_operator(
        string value,
        string symbol,
        string reason,
        string advice
    )
    {
        var unit = $"query read() {{ from b in Booking select {{ value = {value} }} }}";
        var result = Run(unit);

        await Assert.That(result.Diagnostics.Length).IsEqualTo(1);

        var error = result.Diagnostics[0];
        var message = error.GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(error.Id).IsEqualTo("ORM065");
        await Assert.That(error.Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(message).Contains(reason);
        await Assert.That(message).Contains(advice);

        await Assert
            .That(error.Location.GetLineSpan().StartLinePosition.Character)
            .IsEqualTo(
                unit.IndexOf(value, System.StringComparison.Ordinal)
                    + value.IndexOf($" {symbol} ", System.StringComparison.Ordinal)
                    + 1
            );
    }

    [Test]
    [Arguments("b.starts * 2", "'*' does not take a DateTime")]
    [Arguments("b.starts / b.first_day", "'/' does not take a DateTime")]
    [Arguments("b.starts + b.many", "only a Date takes days, as an Int or a Short")]
    [Arguments("b.starts + b.local", "'+' does not take a DateTime and a LocalDateTime")]
    public async Task What_has_no_other_form_gets_no_advice(string value, string ending)
    {
        var result = Run($"query read() {{ from b in Booking select {{ value = {value} }} }}");

        await Assert.That(result.Diagnostics.Length).IsEqualTo(1);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .EndsWith(ending);
    }

    [Test]
    [Arguments("b.first_day += 1", null)]
    [Arguments("b.first_day -= b.few", null)]
    [Arguments("b.nights = b.last_day - b.first_day", null)]
    [Arguments("b.first_day += b.many", "not a Long")]
    [Arguments("b.first_day -= b.first_day", "not a Date")]
    [Arguments("b.starts += 1", "days, hours or seconds")]
    public async Task A_member_is_moved_by_a_number_of_days(string assignment, string? problem)
    {
        var result = Run(
            $"mutation move(id: Int) {{ update Booking b where b.id == id set {{ {assignment} }} }}"
        );

        await Assert
            .That(
                string.Join(
                    '\n',
                    result.Diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture))
                )
            )
            .Contains(problem ?? string.Empty);

        await Assert.That(result.Diagnostics.Length).IsEqualTo(problem is null ? 0 : 1);
    }

    [Test]
    public async Task A_text_added_to_a_moment_is_not_told_of_a_unit()
    {
        var result = Run(
            "mutation move(id: Int) { update Booking b where b.id == id set { b.starts += b.name } }"
        );

        await Assert.That(result.Diagnostics.Length).IsEqualTo(1);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .EndsWith("cannot be added to or subtracted from a DateTime");
    }

    [Test]
    [Arguments("check(first_day + 1 > \"2026-01-01\" && last_day > first_day)", null)]
    [Arguments("check((last_day - first_day) * 2 < 60)", null)]
    [Arguments("index(first_day, where: last_day > first_day + 7)", null)]
    [Arguments("check(starts + 1 > starts && last_day > first_day)", "ORM132")]
    [Arguments("check(1 + first_day > last_day)", "ORM132")]
    public async Task A_rule_of_the_schema_takes_it_as_a_unit_does(string rule, string? id)
    {
        var result = Run(
            $"entity Visit {{ id: Int @primary; first_day: Date; last_day: Date; starts: DateTime; rules {{ {rule} }} }}"
        );

        await Assert
            .That(string.Join(' ', result.Diagnostics.Select(x => x.Id)))
            .IsEqualTo(id ?? string.Empty);
    }

    // As deep as it is long, and the compiler has little room for it.
    [Test]
    public async Task A_long_chain_of_days_is_read()
    {
        var chain = string.Concat(Enumerable.Repeat(" + 1", 200));

        var result = Run(
            $"query read() {{ from b in Booking select {{ value = b.first_day{chain} }} }}"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    private static string Text(GeneratorDriverRunResult result) =>
        string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

    private static GeneratorDriverRunResult Run(string units) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    $$"""
                    module app

                    entity Booking {
                      id: Int @primary
                      first_day: Date
                      last_day: Date?
                      starts: DateTime
                      local: LocalDateTime
                      opens: Time
                      name: String
                      nights: Int?
                      some: Int?
                      few: Short
                      tiny: Byte
                      many: Long
                      price: Decimal
                    }

                    {{units}}
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
