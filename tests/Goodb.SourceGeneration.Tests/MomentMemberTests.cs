using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 093: the members of a <c>Date</c> and of a <c>LocalDateTime</c>.</summary>
public sealed class MomentMemberTests
{
    [Test]
    [Arguments("at.date", "global::System.DateOnly")]
    [Arguments("at.time", "global::System.TimeOnly")]
    [Arguments("at.year", "int")]
    [Arguments("at.month", "int")]
    [Arguments("at.day", "int")]
    [Arguments("at.hour", "int")]
    [Arguments("until.date", "global::System.DateOnly?")]
    [Arguments("until.hour", "int?")]
    [Arguments("on.year", "int")]
    [Arguments("on.month", "int")]
    [Arguments("on.day", "int")]
    [Arguments("due.year", "int?")]
    public async Task A_member_has_its_type_and_is_missing_with_its_value(string path, string type)
    {
        var result = Run($"query read() {{ from s in Sale select {{ value = s.{path} }} }}");

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains($"{type} Value");
    }

    [Test]
    public async Task Each_database_reads_a_member_its_own_way()
    {
        var generated = Text(
            Run("query read() { from s in Sale select { s.at.date; s.at.hour } }")
        );

        await Assert.That(generated).Contains("CAST(");
        await Assert.That(generated).Contains("extract(hour FROM ");
        await Assert.That(generated).Contains("substr(");
    }

    [Test]
    public async Task A_member_is_read_wherever_a_value_is()
    {
        var result = Run(
            """
            query everywhere(on: Date, at: LocalDateTime?) {
              from r in Refund
              let day = r.sale.at.date
              where day == on && day.year == on.year && (at ?? r.sale.at).hour > 3
              order by r.sale.at.time
              select { day; r.sale.on.month; hour = at.hour }
            }

            query grouped() {
              from s in Sale
              group s by s.at.year, day = s.at.date into g
              select { g.year; g.day; g.day.month; last = max(from s in g select s.at).date }
            }

            mutation align(id: Int) { update Sale s where s.id == id set { s.on = s.at.date } }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_column_of_the_same_name_is_read_before_a_member_of_a_value()
    {
        var result = Run("query read() { from p in Plan select { value = p.date; p.sale.year } }");

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result)).Contains("string Value");
        await Assert.That(Text(result)).DoesNotContain("extract(");
    }

    [Test]
    [Arguments("s.sold_at.date")]
    [Arguments("(s.sold_at).year")]
    [Arguments("s.sold_at.hour")]
    public async Task A_DateTime_has_no_day_until_somebody_says_where(string expression)
    {
        var result = Run($"query read() {{ from s in Sale select {{ value = {expression} }} }}");

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM678"]);
        await Assert.That(Message(result)).Contains("in zone \"America/Sao_Paulo\"");
    }

    [Test]
    [Arguments("s.on.date", "'date' is a member of a LocalDateTime, not of a Date")]
    [Arguments("s.on.hour", "'hour' is a member of a LocalDateTime, not of a Date")]
    [Arguments("s.name.year", "'year' is a member of a LocalDateTime or a Date, not of a String")]
    public async Task A_type_has_only_its_own_members(string expression, string message)
    {
        var result = Run($"query read() {{ from s in Sale select {{ value = {expression} }} }}");

        await Assert.That(result.Diagnostics.Length).IsEqualTo(1);
        await Assert.That(Message(result)).Contains(message);
    }

    [Test]
    public async Task A_reference_without_such_a_member_is_still_an_unknown_member()
    {
        var result = Run("query read() { from r in Refund select { value = r.sale.month } }");

        await Assert.That(Message(result)).Contains("'month'");
        await Assert.That(Message(result)).DoesNotContain("LocalDateTime");
    }

    [Test]
    [Arguments("s.id; local.date")]
    [Arguments("local.date")]
    [Arguments("local.year; s.id; local.month")]
    [Arguments("local.date.year")]
    [Arguments("s.id; s.at.date.month")]
    [Arguments("s.until.date.day; local.date")]
    public async Task A_member_of_a_named_value_is_selected_by_its_own_name(string members)
    {
        var result = Run(
            $"query read() {{ from s in Sale let local = s.at select {{ {members} }} }}"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    private static string Text(GeneratorDriverRunResult result) =>
        string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

    private static string Message(GeneratorDriverRunResult result) =>
        string.Join(
            "\n",
            result.Diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture))
        );

    private static GeneratorDriverRunResult Run(string units) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    $$"""
                    module app

                    entity Sale {
                      id: Int @primary
                      name: String
                      sold_at: DateTime
                      at: LocalDateTime
                      until: LocalDateTime?
                      on: Date
                      due: Date?
                      year: Int
                    }

                    entity Refund { id: Int @primary; sale: Sale }
                    entity Plan { id: Int @primary; date: String; sale: Sale }

                    {{units}}
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
