using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A <c>LocalDateTime</c> and a <c>DateTime</c> do not mix, and neither do their literals.</summary>
public sealed class LocalDateTimeTests
{
    private const string Schema = """
        entity Event {
          id: Int { constraint primary; }
          local: LocalDateTime;
          instant: DateTime;
          place: Place;
        }
        entity Place {
          id: Int { constraint primary; }
          opens: LocalDateTime;
        }
        entity Day { starts: LocalDateTime { constraint primary; } }
        entity Slot { id: Int { constraint primary; } day: Day; }

        """;

    [Test]
    [Arguments("query q(@at: DateTime) { from e in Event where e.local == @at select e }")]
    [Arguments("query q(@at: LocalDateTime) { from e in Event where e.instant < @at select e }")]
    [Arguments(
        "query q(@at: optional DateTime) { from e in Event where e.local == @at when @at select e }"
    )]
    [Arguments("query q(@at: DateTime) { from e in Event where e.place.opens >= @at select e }")]
    [Arguments("mutation m(@at: DateTime) { delete Event e where e.local == @at }")]
    [Arguments(
        "mutation m(@at: DateTime, @id: Int) { update Event e where e.id == @id set { e.local = @at } }"
    )]
    [Arguments(
        "mutation m(@at: LocalDateTime, @id: Int) { update Event e where e.id == @id set { e.instant = @at } }"
    )]
    [Arguments("mutation m(@at: DateTime, @id: Int) { insert Slot s { s.id = @id s.day = @at } }")]
    [Arguments("query q(@at: List<DateTime>) { from e in Event where e.local in @at select e }")]
    [Arguments(
        "query q(@at: List<LocalDateTime>) { from e in Event where e.instant not in @at select e }"
    )]
    [Arguments(
        "query q(@at: optional DateTime) { from e in Event where e.place.opens == @at when @at select e }"
    )]
    [Arguments("query q() { from e in Event where e.local < e.instant select e }")]
    [Arguments("query q() { from e in Event select { at = e.id > 0 ? e.local : e.instant } }")]
    [Arguments(
        "query q(@at: DateTime) { from e in Event order by e.id > 0 ? @at : e.local select e }"
    )]
    public async Task Parameter_of_the_other_type_reports_ORM048(string unit) =>
        await AssertReports(Run(Schema + unit), "ORM048");

    [Test]
    [Arguments("constraint check (a == b);")]
    [Arguments("constraint check (a > (b));")]
    [Arguments("constraint check (a > \"2024-01-01T00:00:00\" && b >= a);")]
    public async Task Check_that_compares_the_two_types_reports_ORM048(string constraint) =>
        await AssertReports(
            Run(
                "entity E { id: Int { constraint primary; } a: LocalDateTime; b: DateTime; "
                    + constraint
                    + " }"
            ),
            "ORM048"
        );

    [Test]
    public async Task Check_that_bounds_each_type_on_its_own_is_accepted()
    {
        var result = Run(
            "entity E { id: Int { constraint primary; } a: LocalDateTime; b: DateTime; "
                + "constraint check (a > \"2024-01-01T00:00:00\" && b > \"2024-01-01T00:00:00Z\"); }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("flag == (i < l)")]
    [Arguments("(i > j) == (i < l)")]
    [Arguments("((l)) <= ((i))")]
    public async Task Comparison_of_the_two_types_inside_a_group_reports_ORM048(string check) =>
        await AssertReports(RunCheck(check), "ORM048");

    [Test]
    [Arguments("(l > m) == (i > j)")]
    [Arguments("(i > j) == (l > m)")]
    [Arguments("(l > \"2024-01-01T00:00:00\") == (i > \"2024-01-01T00:00:00Z\")")]
    [Arguments("(i > j) == (\"2024-01-01T00:00:00\" < l)")]
    public async Task Comparisons_of_each_type_with_its_own_are_accepted(string check)
    {
        var result = RunCheck(check);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task With_binding_of_the_other_type_reports_ORM044() =>
        await AssertReports(
            Run(
                Schema
                    + "mutation m(@id: Int, @place: Int) { "
                    + "with a = (update Event e where e.id == @id set { e.id = @id } returning e.instant) "
                    + "insert Place p { p.id = @place p.opens = a } }"
            ),
            "ORM044"
        );

    [Test]
    [Arguments("mutation m(@id: Int) { insert Place p { p.id = @id p.opens = std::now() } }")]
    [Arguments(
        "mutation m(@id: Int) { update Event e where e.id == @id set { e.local = std::now() } }"
    )]
    [Arguments("mutation m(@id: Int) { insert Slot s { s.id = @id s.day = std::now() } }")]
    public async Task Now_assigned_to_a_LocalDateTime_reports_ORM049(string unit) =>
        await AssertReports(Run(Schema + unit), "ORM049");

    [Test]
    [Arguments("\"2024-01-01T10:00:00Z\"")]
    [Arguments("\"2024-01-01T10:00:00-03:00\"")]
    [Arguments("\"2024-01-01\"")]
    [Arguments("\"2024-13-01T10:00:00\"")]
    [Arguments("\"tomorrow\"")]
    [Arguments("5")]
    public async Task Assigned_literal_that_is_not_a_local_time_reports_ORM050(string literal) =>
        await AssertReports(
            Run(
                Schema
                    + $"mutation m(@id: Int) {{ insert Place p {{ p.id = @id p.opens = {literal} }} }}"
            ),
            "ORM050"
        );

    [Test]
    [Arguments("at: LocalDateTime { constraint min(\"2024-01-01T00:00:00Z\"); }")]
    [Arguments("at: LocalDateTime { constraint one_of(\"2024-01-01\"); }")]
    [Arguments("at: LocalDateTime; constraint check (at > \"2024-01-01T00:00:00+01:00\");")]
    public async Task Constraint_literal_that_is_not_a_local_time_reports_ORM050(string members) =>
        await AssertReports(
            Run($"entity Event {{ id: Int {{ constraint primary; }} {members} }}"),
            "ORM050"
        );

    [Test]
    public async Task Constraint_literal_is_rendered_without_a_zone_for_each_dialect()
    {
        var result = Run(
            "entity Event { id: Int { constraint primary; } at: LocalDateTime; "
                + "constraint check (at > \"2024-01-01T09:30\"); }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = string.Concat(result.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(generated).Contains("TIMESTAMP '2024-01-01 09:30:00.000000'");
        await Assert.That(generated).Contains("\"at\" > '2024-01-01 09:30:00.000000'");
    }

    private static GeneratorDriverRunResult RunCheck(string check) =>
        Run(
            "entity E { id: Int { constraint primary; } flag: Bool; i: DateTime; j: DateTime; "
                + $"l: LocalDateTime; m: LocalDateTime; constraint check ({check}); }}"
        );

    private static async Task AssertReports(GeneratorDriverRunResult result, string id) =>
        await Assert
            .That(
                string.Join(
                    '\n',
                    result.Diagnostics.Select(x =>
                        x.Id == id ? id : x.GetMessage(CultureInfo.InvariantCulture)
                    )
                )
            )
            .IsEqualTo(id);

    private static GeneratorDriverRunResult Run(string source) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app;\n" + source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
