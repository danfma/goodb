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
    [Arguments("check(at.year > 2000)")]
    [Arguments("check(sold_at in zone \"UTC\" > at)")]
    [Arguments("postgres::policy(at.year > 2000)")]
    [Arguments("postgres::policy(sold_at in zone \"UTC\" > at)")]
    [Arguments("index(at.year)")]
    public async Task A_rule_of_the_schema_takes_no_part_of_a_time(string rule)
    {
        var result = Run(
            $"entity Visit {{ id: Int @primary; sold_at: DateTime; at: LocalDateTime; rules {{ {rule} }} }}"
        );

        await Assert.That(result.Diagnostics.Length).IsGreaterThan(0);
        await Assert
            .That(result.Diagnostics.All(x => x.Id.StartsWith("ORM", StringComparison.Ordinal)))
            .IsTrue();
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

                    {{units}}
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
