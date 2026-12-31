using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 093: <c>instant in zone name</c>, the time on the walls of a place.</summary>
public sealed class InZoneTests
{
    [Test]
    public async Task The_day_of_an_instant_is_a_key_of_a_group()
    {
        var result = Run(
            """
            query sales_by_day(tz: String) {
              from s in Sale
              let local = s.sold_at in zone tz
              group s by day = local.date into g
              order by g.day
              select { g.day; total = sum(from s in g select s.amount) }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains("AT TIME ZONE $1");
        await Assert.That(Text(result)).Contains("goodb_in_zone(");
        await Assert.That(Text(result)).Contains("global::System.DateOnly Day");
    }

    [Test]
    [Arguments("\"America/Sao_Paulo\"")]
    [Arguments("\"UTC\"")]
    [Arguments("tz")]
    [Arguments("s.tz")]
    [Arguments("s.shop.tz")]
    [Arguments("session::tz")]
    public async Task A_zone_is_a_literal_a_parameter_a_member_or_a_value_of_the_session(
        string zone
    )
    {
        var result = Run(
            $"query read(tz: String) {{ from s in Sale where s.name != tz select {{ value = s.sold_at in zone {zone} }} }}"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains("global::System.DateTime Value");
    }

    [Test]
    [Arguments("s.paid_at in zone tz", "global::System.DateTime? Value")]
    [Arguments("s.sold_at in zone s.other_tz", "global::System.DateTime? Value")]
    [Arguments("(s.sold_at in zone s.other_tz).year", "int? Value")]
    [Arguments("std::now() in zone tz", "global::System.DateTime Value")]
    public async Task A_missing_instant_or_zone_gives_a_missing_time(
        string expression,
        string member
    )
    {
        var result = Run(
            $"query read(tz: String) {{ from s in Sale where s.name != tz select {{ value = {expression} }} }}"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains(member);
    }

    [Test]
    public async Task It_binds_tighter_than_a_comparison()
    {
        var result = Run(
            """
            query at(tz: String, at: LocalDateTime) {
              from s in Sale
              where s.sold_at in zone tz >= at && at > s.sold_at in zone "UTC"
                && s.sold_at in zone tz != "2026-01-01T00:00"
              order by s.sold_at in zone tz descending
              select s
            }

            mutation close(tz: String) {
              update Sale s where (s.sold_at in zone tz).hour > 20 set { s.name = "late" }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_parameter_and_a_member_are_still_called_zone()
    {
        var result = Run(
            """
            query in_list(zone: List<Int>) { from s in Sale where s.id in zone order by s.id select s }
            query not_in_list(zone: List<Int>) { from s in Sale where s.id not in zone && s.id > 1 select s }
            query list_in_a_shape(zone: List<Int>) {
              from s in Sale
              select {
                found = s.id in zone
                name = s.name
              }
            }
            query of_a_member(zone: String) { from p in Place where p.zone == zone select { p.zone } }
            query twice(zone: String) { from s in Sale select { value = s.sold_at in zone zone } }
            query row_called_zone(id: Int) { from zone in Place where id in zone.numbers select { zone.id } }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("America/Sao_Paolo")]
    [Arguments("america/sao_paulo")]
    [Arguments("BRT")]
    [Arguments("EST")]
    [Arguments("MST")]
    [Arguments("HST")]
    [Arguments("EST5EDT")]
    [Arguments("CST6CDT")]
    [Arguments("MST7MDT")]
    [Arguments("PST8PDT")]
    [Arguments("WET")]
    [Arguments("CET")]
    [Arguments("MET")]
    [Arguments("EET")]
    [Arguments("-03:00")]
    [Arguments("E. South America Standard Time")]
    [Arguments("")]
    public async Task A_literal_that_is_no_name_of_IANA_is_refused(string zone)
    {
        var result = Run(
            $"query read() {{ from s in Sale select {{ value = s.sold_at in zone \"{zone}\" }} }}"
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM677"]);
    }

    [Test]
    [Arguments("s.name in zone \"UTC\"", "a DateTime, not a String")]
    [Arguments("s.at in zone \"UTC\"", "a DateTime, not a LocalDateTime")]
    [Arguments("s.sold_at in zone s.id", "a String, not a Int")]
    [Arguments(
        "s.sold_at in zone lower(s.name)",
        "a literal, a parameter, a member or a value of the session"
    )]
    [Arguments("(s.sold_at in zone tz).week", "which has 'date', 'time', 'year'")]
    public async Task Only_an_instant_is_read_in_a_zone_and_only_a_name_is_one(
        string expression,
        string message
    )
    {
        var result = Run(
            $"query read(tz: String) {{ from s in Sale where s.tz == tz select {{ value = {expression} }} }}"
        );

        await Assert.That(result.Diagnostics.Length).IsEqualTo(1);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(message);
    }

    [Test]
    [Arguments(
        "check(at.year > 2000)",
        "ORM132",
        "does not read the parts of a date or of a moment"
    )]
    [Arguments("check(sold_at in zone \"UTC\" > at)", "ORM001", "'in zone' is not taken")]
    [Arguments(
        "postgres::policy(at.year > 2000 && session::tz != \"\")",
        "ORM358",
        "does not read the parts of a date or of a moment"
    )]
    [Arguments(
        "postgres::policy(sold_at in zone \"UTC\" > at)",
        "ORM001",
        "'in zone' is not taken"
    )]
    [Arguments("index(at.year)", "ORM031", "'at.year', which is not defined")]
    public async Task A_rule_of_the_schema_takes_no_part_of_a_time(
        string rule,
        string id,
        string message
    )
    {
        var result = Run(
            $"entity Visit {{ id: Int @primary; sold_at: DateTime; at: LocalDateTime; rules {{ {rule} }} }}"
        );

        var said = string.Join(
            '\n',
            result.Diagnostics.Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}")
        );

        await Assert.That(said).Contains(id + " ");
        await Assert.That(said).Contains(message);
    }

    [Test]
    [Arguments("check")]
    [Arguments("postgres::policy")]
    public async Task A_rule_says_that_it_takes_no_time_zone(string rule)
    {
        var result = Run(
            $"entity Visit {{ id: Int @primary; sold_at: DateTime; at: LocalDateTime; rules {{ {rule}(sold_at in zone \"UTC\" > at) }} }}"
        );

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'in zone' is not taken in a rule of the schema");
    }

    [Test]
    [Arguments("tz", "Require(tz);")]
    [Arguments("session::tz", "Require(__appSessionValues.Tz);")]
    public async Task A_zone_that_is_given_is_judged_by_generated_code(string zone, string judged)
    {
        var result = Run(
            $"query read(tz: String) {{ from s in Sale where s.name != tz select {{ value = s.sold_at in zone {zone} }} }}"
        );

        await Assert.That(Text(result)).Contains("Mapping.TimeZoneName." + judged);
        await Assert.That(Text(result)).DoesNotContain("AT TIME ZONE CASE");
    }

    [Test]
    [Arguments("let z = tz", "z")]
    [Arguments("where s.name == tz", "tz")]
    public async Task A_parameter_is_judged_however_it_is_used(string clause, string zone)
    {
        var result = Run(
            $"query read(tz: String) {{ from s in Sale {clause} select {{ value = s.sold_at in zone {zone} }} }}"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains("Mapping.TimeZoneName.Require(tz);");
    }

    [Test]
    [Arguments("s.tz")]
    [Arguments("s.other_tz")]
    [Arguments("s.shop.tz")]
    public async Task A_zone_of_a_column_is_guarded_in_the_SQL_of_PostgreSQL(string zone)
    {
        var result = Run(
            $"query read() {{ from s in Sale select {{ value = s.sold_at in zone {zone} }} }}"
        );

        await Assert.That(Text(result)).Contains("AT TIME ZONE CASE WHEN ");
        await Assert.That(Text(result)).Contains("ELSE '<' || replace(");
        await Assert.That(Text(result)).Contains(", '>', '') END)");
        await Assert.That(Text(result)).DoesNotContain("TimeZoneName.Require");
    }

    [Test]
    public async Task A_literal_is_neither_guarded_nor_judged_again()
    {
        var result = Run(
            "query read() { from s in Sale select { value = s.sold_at in zone \"UTC\" } }"
        );

        await Assert.That(Text(result)).DoesNotContain("AT TIME ZONE CASE");
        await Assert.That(Text(result)).DoesNotContain("TimeZoneName.Require");
    }

    [Test]
    public async Task A_mutation_judges_the_zone_before_its_first_statement()
    {
        var result = Run(
            """
            mutation close(id: Int, tz: String) {
              update Shop h where h.id == id set { h.tz = "UTC" }
              update Sale s where s.id == id && (s.sold_at in zone tz).hour > 20 set { s.name = "late" }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var text = Text(result);
        var method = text.Substring(text.IndexOf(" Close(", StringComparison.Ordinal));
        var judged = method.IndexOf("TimeZoneName.Require(tz);", StringComparison.Ordinal);
        var sent = method.IndexOf("await ", StringComparison.Ordinal);

        await Assert.That(judged).IsGreaterThan(0);
        await Assert.That(sent).IsGreaterThan(judged);
    }

    // A text of the unit, however it comes to the zone.
    [Test]
    public async Task A_constant_of_a_let_that_is_no_name_is_refused_at_the_zone()
    {
        const string unit =
            "query read() { from s in Sale let z = \"-03:00\" select { value = s.sold_at in zone z } }";

        var result = Run(unit);

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM677"]);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'-03:00'");

        var column = result.Diagnostics[0].Location.GetLineSpan().StartLinePosition.Character;
        var line = result.Diagnostics[0].Location.GetLineSpan().StartLinePosition.Line;
        var written = result.Diagnostics[0].Location.SourceSpan.Length;

        await Assert.That(written).IsGreaterThan(0);
        await Assert.That(line).IsGreaterThan(0);
        await Assert.That(column).IsEqualTo(unit.IndexOf("zone z", StringComparison.Ordinal) + 5);
    }

    [Test]
    public async Task A_constant_of_a_let_that_is_a_name_needs_no_guard()
    {
        var result = Run(
            "query read() { from s in Sale let z = \"UTC\" select { value = s.sold_at in zone z } }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).DoesNotContain("AT TIME ZONE CASE");
    }

    [Test]
    public async Task An_expression_with_a_parameter_is_guarded_in_the_SQL()
    {
        var result = Run(
            "query read(tz: String) { from s in Sale let z = s.other_tz ?? tz select { value = s.sold_at in zone z } }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains("AT TIME ZONE CASE WHEN ");
        await Assert.That(Text(result)).DoesNotContain("TimeZoneName.Require");
    }

    [Test]
    public async Task A_parameter_that_a_binding_holds_is_judged_and_guarded()
    {
        var result = Run(
            """
            mutation rename(id: Int, tz: String) {
              with z = (insert Shop x { x.id = id; x.tz = tz } returning x.tz)
              update Sale s where s.id == id && (s.sold_at in zone z).hour > 0 set { s.name = "late" }
            }
            """
        );

        await Assert
            .That(result.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error))
            .IsEmpty();

        var text = Text(result);
        var method = text.Substring(text.IndexOf(" Rename(", StringComparison.Ordinal));
        var judged = method.IndexOf("TimeZoneName.Require(tz);", StringComparison.Ordinal);

        await Assert.That(judged).IsGreaterThan(0);

        await Assert
            .That(method.IndexOf("SqlStatement", StringComparison.Ordinal))
            .IsGreaterThan(judged);

        await Assert.That(method).Contains("AT TIME ZONE CASE WHEN ");
    }

    [Test]
    public async Task A_parameter_named_by_a_let_is_judged_before_it_is_sent()
    {
        var result = Run(
            """
            query due(tz: String) {
              from s in Sale
              let z = tz
              select { at = s.sold_at in zone z }
            }
            """
        );

        var text = Text(result);

        await Assert.That(text).Contains("TimeZoneName.Require(tz);");
        await Assert.That(text).DoesNotContain("AT TIME ZONE CASE");
    }

    [Test]
    [Arguments(
        "where (s.sold_at in zone tz).year == year when year where (s.sold_at in zone tz).month == month when month",
        "if (year != null || month != null)"
    )]
    [Arguments(
        "where (s.sold_at in zone tz).year == year when year where (s.sold_at in zone tz).hour > 1",
        ""
    )]
    public async Task A_zone_of_several_places_is_judged_when_any_of_them_is_on(
        string filters,
        string condition
    )
    {
        var result = Run(
            $"query read(tz: String, year: Int? = null, month: Int? = null) {{ from s in Sale {filters} select s }}"
        );

        await Assert
            .That(result.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error))
            .IsEmpty();

        var lines = Text(result).Split('\n').Select(x => x.Trim()).ToList();
        var require = lines.FindIndex(x =>
            x.EndsWith("TimeZoneName.Require(tz);", StringComparison.Ordinal)
        );
        var above = lines[require - 2];
        var written = above.StartsWith("if (", StringComparison.Ordinal) ? above : string.Empty;

        await Assert.That(written).IsEqualTo(condition);
    }

    [Test]
    [Arguments("g.edition.day.year")]
    [Arguments("(g.edition.day).year")]
    public async Task A_member_is_read_of_a_part_of_a_composite_key_of_a_group(string read)
    {
        var result = Run(
            $$"""
            query years() {
              from l in Loan
              group l by l.edition into g
              select { year = {{read}} }
            }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.ToString())).IsEmpty();
    }

    // The key of the day is a column of the slot, so that no other table is read for a member of it.
    [Test]
    [Arguments("update Slot s where s.day.starts.year == 2026 set { s.name = \"late\" }")]
    [Arguments("delete Slot s where s.day.starts.year == 2026")]
    [Arguments(
        "insert Slot s matched by s.id { s.id = 1; s.name = \"late\"; s.day.starts = at } else update same if s.day.starts.month == 1"
    )]
    public async Task A_member_of_a_key_column_is_read_of_the_row_itself(string command)
    {
        var result = Run(
            $$"""
            entity Day { starts: LocalDateTime @primary }
            entity Slot { id: Int @primary; name: String; day: Day }
            mutation write(at: LocalDateTime) { {{command}} }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).DoesNotContain("EXISTS (");
    }

    // 'pick' and 'for' open a clause, so a list called 'zone' is read before them.
    [Test]
    [Arguments("order by s.id in zone pick 1 per s.tz select s")]
    [Arguments("where s.id in zone for update select s")]
    public async Task A_list_called_zone_is_read_before_the_next_clause(string clauses)
    {
        var result = Run($"query read(zone: List<Int>) {{ from s in Sale {clauses} }}");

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

                    session tz: String

                    entity Shop { id: Int @primary; tz: String }

                    entity Sale {
                      id: Int @primary
                      name: String
                      sold_at: DateTime
                      paid_at: DateTime?
                      at: LocalDateTime
                      tz: String
                      other_tz: String?
                      amount: Decimal
                      shop: Shop
                    }

                    entity Place { id: Int @primary; zone: String; numbers: Set<Int> }
                    entity Edition { code: Int; day: LocalDateTime; rules { primary(code, day) } }
                    entity Loan { id: Int @primary; edition: Edition }

                    {{units}}
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
