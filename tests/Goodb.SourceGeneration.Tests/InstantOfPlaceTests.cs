using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 109: <c>datetime(day, time, zone)</c>, the instant of a date and a time of a place.</summary>
public sealed class InstantOfPlaceTests
{
    [Test]
    public async Task The_first_query_of_the_specification_has_the_SQL_that_it_shows()
    {
        var result = Run(
            """
            query still_valid(tenant: Int, day: Date) {
              from p in Pass
              where p.tenant.id == tenant && p.until > datetime(day, "00:00", p.tenant.tz)
              select p
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        await Assert
            .That(Text(result))
            .Contains("> ((CAST($2 AS date) + TIME '00:00:00') AT TIME ZONE CASE WHEN ");

        await Assert.That(Text(result)).Contains("goodb_instant(@p2, '00:00:00', ");
    }

    [Test]
    [Arguments(
        "datetime(day, time, tz)",
        "((CAST($3 AS date) + CAST($1 AS time)) AT TIME ZONE $2)"
    )]
    [Arguments(
        "datetime(\"2026-03-08\", \"02:30\", \"America/New_York\")",
        "((DATE '2026-03-08' + TIME '02:30:00') AT TIME ZONE $3)"
    )]
    [Arguments(
        "datetime(\"9999-12-31\", (\"12:00:00.5\"), \"UTC\")",
        "((DATE 'infinity' + TIME '12:00:00.500000') AT TIME ZONE $3)"
    )]
    [Arguments(
        "datetime((p.until in zone tz).date, (p.until in zone tz).time, tz)",
        " AS date) + CAST("
    )]
    [Arguments("datetime(p.day, p.opens, session.tz)", "\"day\" + ")]
    [Arguments("datetime(day ?? p.day, p.id > 1 ? \"18:00\" : time, tz)", "CAST(CASE WHEN ")]
    public async Task Each_argument_is_a_literal_a_parameter_a_member_or_what_is_computed(
        string call,
        string sql
    )
    {
        var result = Run(
            $"query read(day: Date?, time: Time, tz: String) {{ from p in Pass where p.opens != time && p.tz != tz select {{ value = {call}; given = day }} }}"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains(sql);
    }

    [Test]
    [Arguments("datetime(p.day, p.opens, tz)", "global::System.DateTime Value")]
    [Arguments("datetime(p.last_day, p.opens, tz)", "global::System.DateTime? Value")]
    [Arguments("datetime(p.day, p.closes, tz)", "global::System.DateTime? Value")]
    [Arguments("datetime(p.day, p.opens, p.other_tz)", "global::System.DateTime? Value")]
    public async Task A_missing_argument_gives_a_missing_instant(string call, string member)
    {
        var result = Run(
            $"query read(tz: String) {{ from p in Pass where p.tz != tz select {{ value = {call} }} }}"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains(member);
    }

    [Test]
    [Arguments("datetime(p.until, \"00:00\", tz)", "p.until", "write '(p.until in zone tz).date'")]
    [Arguments("datetime(p.local, \"00:00\", tz)", "p.local", "write '.date' after it")]
    [Arguments("datetime(p.day, p.until, tz)", "p.until", "write '(p.until in zone tz).time'")]
    [Arguments("datetime(p.day, p.local, tz)", "p.local", "write '.time' after it")]
    [Arguments(
        "datetime(p.opens, p.opens, tz)",
        "p.opens, p.opens",
        "a Date as its first argument, not a Time"
    )]
    [Arguments(
        "datetime(p.day, p.day, tz)",
        "p.day, tz",
        "a Time as its second argument, not a Date"
    )]
    [Arguments("datetime(p.day, p.opens, p.id)", "p.id", "is a String, not a Int")]
    [Arguments("datetime(5, p.opens, tz)", "5", "5 is not a value of type Date")]
    [Arguments("datetime(\"2026-02-30\", p.opens, tz)", "\"2026-02-30\"", "")]
    [Arguments("datetime(p.day, \"24:00\", tz)", "\"24:00\"", "")]
    public async Task An_argument_of_another_type_is_an_error_at_the_argument(
        string call,
        string place,
        string message
    )
    {
        var unit =
            $"query read(tz: String) {{ from p in Pass where p.tz != tz select {{ value = {call} }} }}";

        var result = Run(unit);

        await Assert.That(result.Diagnostics.Length).IsEqualTo(1);

        var error = result.Diagnostics[0];

        await Assert.That(error.Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(error.GetMessage(CultureInfo.InvariantCulture)).Contains(message);

        await Assert
            .That(error.Location.GetLineSpan().StartLinePosition.Character)
            .IsEqualTo(unit.LastIndexOf(place, System.StringComparison.Ordinal));
    }

    [Test]
    [Arguments("datetime(p.day, p.opens)")]
    [Arguments("datetime(p.day, p.opens, tz, tz)")]
    public async Task It_takes_three_arguments(string call)
    {
        var result = Run(
            $"query read(tz: String) {{ from p in Pass where p.tz != tz select {{ value = {call} }} }}"
        );

        await Assert
            .That(result.Diagnostics.Single().GetMessage(CultureInfo.InvariantCulture))
            .Contains(
                "'datetime' takes three arguments, as in 'datetime(day: Date, time: Time, zone: String): DateTime'"
            );
    }

    [Test]
    [Arguments("America/Sao_Paolo")]
    [Arguments("-03:00")]
    [Arguments("EST")]
    public async Task A_constant_zone_that_is_no_name_of_IANA_is_refused(string zone)
    {
        var result = Run(
            $"query read() {{ from p in Pass select {{ value = datetime(p.day, p.opens, \"{zone}\") }} }}"
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM677"]);
    }

    [Test]
    [Arguments("tz", "Require(tz);")]
    [Arguments("session.tz", "Require(__appSessionValues.Tz);")]
    public async Task A_zone_that_is_given_is_judged_by_generated_code(string zone, string judged)
    {
        var result = Run(
            $"query read(tz: String) {{ from p in Pass where p.tz != tz select {{ value = datetime(p.day, p.opens, {zone}) }} }}"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains("Mapping.TimeZoneName." + judged);
        await Assert.That(Text(result)).DoesNotContain("AT TIME ZONE CASE");
    }

    [Test]
    public async Task A_zone_of_a_column_is_guarded_in_the_SQL_of_PostgreSQL()
    {
        var result = Run(
            "query read() { from p in Pass select { value = datetime(p.day, p.opens, p.tz) } }"
        );

        await Assert.That(Text(result)).Contains("AT TIME ZONE CASE WHEN ");
        await Assert.That(Text(result)).Contains("ELSE '<' || replace(");
        await Assert.That(Text(result)).DoesNotContain("TimeZoneName.Require");
    }

    [Test]
    public async Task It_is_read_in_every_clause_in_mutations_views_and_functions()
    {
        var result = Run(
            """
            function begins(day: Date, tz: String): DateTime { datetime(day, "00:00", tz) }

            view Opening {
              from p in Pass
              select { p.id; opens_at = datetime(p.day, p.opens, p.tz) }
            }

            query clauses(day: Date, tz: String) {
              from p in Pass
              let start = datetime(day, "00:00", tz)
              join q in Pass on q.until == datetime(p.day, q.opens, tz)
              where p.until > start && p.until < begins(day, p.tz)
              order by datetime(p.day, p.opens, tz)
              select { p.id; start }
            }

            query of_days(tz: String) {
              from p in Pass
              group p by at = datetime(p.day, "00:00", tz) into g
              select { g.at; many = count(from p in g) }
            }

            mutation add(id: Int, day: Date, opens: Time, tz: String, tenant: Int) {
              insert Pass p {
                p.id = id; p.day = day; p.opens = opens; p.tz = tz; p.tenant.id = tenant
                p.local = "2026-01-01T00:00"
                p.until = datetime(day, opens, tz)
              }
              update Pass p where p.until < datetime(day, "00:00", p.tz) set {
                p.until = datetime(p.day, p.opens, p.tz)
              }
              delete Pass p where p.until < datetime(day, "00:00", tz)
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_function_of_the_module_with_its_name_comes_first()
    {
        var result = Run(
            """
            function datetime(day: Date, time: Time, zone: String): DateTime = "make_it"

            query read(opens: Time, tz: String) {
              from p in Pass
              select { own = datetime(p.day, opens, tz); language = std.datetime(p.day, opens, tz) }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains("make_it");
        await Assert.That(Text(result)).Contains("AT TIME ZONE");
    }

    [Test]
    [Arguments("check(datetime(day, \"00:00\", \"UTC\") > until)", "ORM001")]
    [Arguments("check(until > std.datetime(day, \"00:00\", \"UTC\"))", "ORM001")]
    [Arguments("postgres::policy(until > datetime(day, \"00:00\", \"UTC\"))", "ORM001")]
    [Arguments("index(until, where: until > datetime(day, \"00:00\", \"UTC\"))", "ORM001")]
    [Arguments("index(datetime(day, \"00:00\", \"UTC\"))", "ORM508")]
    [Arguments("unique(datetime(day, \"00:00\", \"UTC\"))", "ORM508")]
    [Arguments("unique(std.datetime(day, \"00:00\", \"UTC\"))", "ORM508")]
    public async Task A_rule_of_the_schema_says_to_store_the_instant(string rule, string id)
    {
        var result = Run(
            $"entity Visit {{ id: Int @primary; day: Date; until: DateTime; rules {{ {rule} }} }}"
        );

        var error = result.Diagnostics[0];

        await Assert.That(result.Diagnostics.Length).IsEqualTo(1);
        await Assert.That(error.Id).IsEqualTo(id);

        await Assert
            .That(error.GetMessage(CultureInfo.InvariantCulture))
            .Contains(
                "datetime' is not taken in a rule of the schema, as a check, a policy or an index; store the instant in a member"
            );
    }

    [Test]
    [Arguments("datetime(\"2026-01-01\", \"00:00\", \"UTC\")", "is not called here")]
    [Arguments("std.datetime(\"2026-01-01\", \"00:00\", \"UTC\")", "gives no default")]
    public async Task A_default_takes_none(string call, string reason)
    {
        var result = Run($"entity Visit {{ id: Int @primary; until: DateTime @default({call}) }}");

        await Assert.That(result.Diagnostics.Length).IsEqualTo(1);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(reason);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("store the instant in a member");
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

                    session tz: String

                    entity Tenant { id: Int @primary; tz: String }

                    entity Pass {
                      id: Int @primary
                      tenant: Tenant
                      until: DateTime
                      local: LocalDateTime
                      day: Date
                      last_day: Date?
                      opens: Time
                      closes: Time?
                      tz: String
                      other_tz: String?
                    }

                    {{units}}
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
