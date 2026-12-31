using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Feature 093: where a condition compares the day of a stored instant, the statement also bounds the instant, so that
/// its index is used.
/// </summary>
public sealed class InstantRangeTests
{
    private const string Midnight = ")::timestamp AT TIME ZONE 'UTC')";

    [Test]
    [Arguments("local.date == day", " - 1", " + 2")]
    [Arguments("local.date < day", null, " + 1")]
    [Arguments("local.date <= day", null, " + 2")]
    [Arguments("local.date > day", "", null)]
    [Arguments("local.date >= day", " - 1", null)]
    [Arguments("day == local.date", " - 1", " + 2")]
    [Arguments("day > local.date", null, " + 1")]
    [Arguments("day >= local.date", null, " + 2")]
    [Arguments("day < local.date", "", null)]
    [Arguments("day <= local.date", " - 1", null)]
    public async Task A_comparison_of_the_day_bounds_the_instant(
        string condition,
        string? from,
        string? to
    )
    {
        var text = Text(
            $$"""
            query read(tz: String, day: Date) {
              from s in Sale
              let local = s.sold_at in zone tz
              where {{condition}}
              select s
            }
            """
        );

        var lower = from is null ? string.Empty : $" AND \"s\".\"sold_at\" >= (($2{from}{Midnight}";
        var upper = to is null ? string.Empty : $" AND \"s\".\"sold_at\" <= (($2{to}{Midnight}";

        await Assert.That(text).Contains(lower + upper);
        await Assert.That(Count(text, "sold_at\" >= ")).IsEqualTo(from is null ? 0 : 2);
        await Assert.That(Count(text, "sold_at\" <= ")).IsEqualTo(to is null ? 0 : 2);
    }

    [Test]
    public async Task SQLite_bounds_the_instant_by_texts_that_are_never_missing()
    {
        var text = Text(
            "query read(tz: String, day: Date) { from s in Sale where (s.sold_at in zone tz).date == day select s }"
        );

        await Assert
            .That(text)
            .Contains(
                " AND \"sold_at\" >= date(@p2, '-1 days')"
                    + " AND \"sold_at\" <= coalesce(date(@p2, '+2 days'), '9999-12-31 23:59:59.999999')"
            );
    }

    // The bounds may leave no row to read the zone for, and an unknown one is still refused.
    [Test]
    [Arguments("tz", "(now() AT TIME ZONE $1) IS NOT NULL", 1)]
    [Arguments("s.shop.tz", "now()", 0)]
    [Arguments("s.name", "now()", 0)]
    public async Task A_zone_that_is_the_same_for_every_row_is_asked_for_once(
        string zone,
        string asked,
        int times
    )
    {
        var text = Text(
            $"query read(tz: String, day: Date) {{ from s in Sale where s.name != tz && (s.sold_at in zone {zone}).date == day select s }}"
        );

        await Assert.That(Count(text, Regex.Escape(asked))).IsEqualTo(times);
        await Assert.That(Count(text, Regex.Escape("::timestamp AT TIME ZONE 'UTC'"))).IsEqualTo(2);
    }

    // SQLite computes the time in a step of its own, whose block is written on its own too.
    [Test]
    public async Task A_time_that_is_computed_once_is_bounded_once_and_in_its_step()
    {
        var text = Text(
            """
            query read(tz: String, day: Date) {
              from s in Sale
              let local = s.sold_at in zone tz
              where local.date == day
              select { s.id; local.hour }
            }
            """
        );

        await Assert.That(Count(text, "\\+2 days")).IsEqualTo(1);

        await Assert
            .That(text)
            .Matches("AS MATERIALIZED .*FROM \"app.sale\".*\\+2 days.*\\) SELECT");

        await Assert.That(Count(text, Regex.Escape("::timestamp AT TIME ZONE 'UTC'"))).IsEqualTo(2);
    }

    [Test]
    public async Task A_write_bounds_its_own_instant_where_the_zone_is_of_another_row()
    {
        var text = Text(
            "mutation drop(day: Date) { delete Sale s where (s.sold_at in zone s.shop.tz).date == day }"
        );

        await Assert.That(text).Contains(") AND \"s\".\"sold_at\" >= (($1 - 1");
    }

    [Test]
    [Arguments("where (s.sold_at in zone tz).date != day")]
    [Arguments("where !((s.sold_at in zone tz).date == day)")]
    [Arguments("where (s.sold_at in zone tz).date == day || s.name == tz")]
    [Arguments("where (s.sold_at in zone tz).year == day.year")]
    [Arguments("where (s.sold_at in zone tz).date == s.due && s.name == tz && s.due == day")]
    [Arguments("where (s.sold_at in zone tz).date == s.shop.opened && s.shop.opened == day")]
    [Arguments("where ((s.paid_at ?? s.sold_at) in zone tz).date == day")]
    [Arguments("where s.at.date == day && s.name == tz")]
    [Arguments("order by (s.sold_at in zone tz).date == day ? 1 : 0")]
    [Arguments("where ((s.sold_at in zone tz).date == day ? 1 : 0) == 1")]
    public async Task Another_condition_stays_as_it_is(string clause)
    {
        var text = Text(
            $"query read(tz: String, day: Date) {{ from s in Sale {clause} select s }}"
        );

        await Assert.That(text).DoesNotContain("::timestamp AT TIME ZONE 'UTC'");
        await Assert.That(text).DoesNotContain("coalesce(date(");
    }

    [Test]
    public async Task A_group_is_not_bounded_by_its_having_and_its_rows_are_by_their_where()
    {
        var text = Text(
            """
            query read(tz: String, day: Date) {
              from s in Sale
              let local = s.sold_at in zone tz
              where local.date >= day
              group s by day = local.date into g
              where g.day != day
              select { g.day; count = count(g) }
            }
            """
        );

        await Assert.That(Count(text, Regex.Escape("::timestamp AT TIME ZONE 'UTC'"))).IsEqualTo(1);
    }

    // Asked for once it cannot be, and no row says it: with bounds, a wrong one could end a statement in silence.
    [Test]
    [Arguments("zone_of(tz)")]
    [Arguments("zone_of(s.name)")]
    [Arguments("max(from h in Shop select h.tz)")]
    [Arguments("s.shop.tz ?? tz")]
    public async Task A_zone_that_is_neither_asked_for_once_nor_a_column_has_no_bounds(string zone)
    {
        var text = Text(
            $$"""
            function zone_of(name: String): String = "public.zone_of"
            query read(tz: String, day: Date) { from s in Sale let z = {{zone}} where s.name == tz && (s.sold_at in zone z).date == day select s }
            """
        );

        await Assert.That(text).DoesNotContain("::timestamp AT TIME ZONE 'UTC'");
        await Assert.That(text).DoesNotContain("coalesce(date(");
    }

    [Test]
    [Arguments("")]
    [Arguments("order by h.id take 5")]
    public async Task A_value_of_the_query_around_is_no_column_to_take_a_zone_from(string page)
    {
        var text = Text(
            $$"""
            query read(day: Date, tz: String? = null) {
              from h in Shop
              let z = tz ?? "UTC"
              {{page}}
              select { h.id; z; n = count(from s in Sale where (s.sold_at in zone z).date == day) }
            }
            """
        );

        await Assert.That(text).DoesNotContain("::timestamp AT TIME ZONE 'UTC'");
        await Assert.That(text).DoesNotContain("coalesce(date(");
    }

    // The 's' of the query inside is a step on SQLite, and has the name of a table that the query around joins later.
    [Test]
    public async Task A_computed_value_is_no_column_of_a_table_that_has_its_name()
    {
        var text = Text(
            """
            query read(day: Date, tz: String? = null) {
              from h in Shop
              let n = count(from s in Sale
                            let z = tz ?? "UTC"
                            where s.name != z && s.id != count(from p in Sale where (p.sold_at in zone z).date == day))
              join s in Sale on s.shop.id == h.id
              select { h.id; s.name; n }
            }
            """
        );

        await Assert.That(text).DoesNotContain("::timestamp AT TIME ZONE 'UTC'");
        await Assert.That(text).DoesNotContain("coalesce(date(");
    }

    [Test]
    public async Task A_column_of_the_row_around_is_a_zone_of_a_column()
    {
        var text = Text(
            """
            query read(day: Date) {
              from h in Shop
              select { h.id; n = count(from s in Sale where (s.sold_at in zone h.tz).date == day) }
            }
            """
        );

        await Assert.That(Count(text, Regex.Escape("::timestamp AT TIME ZONE 'UTC'"))).IsEqualTo(2);
        await Assert.That(text).DoesNotContain("now()");
    }

    // The places of the rows of a collection that are written in its own subquery, on both databases (#307).
    [Test]
    [Arguments("from h in c.branches order by COUNT select h.id")]
    [Arguments(
        "from h in Branch join o in Shop on o.id == COUNT where h.shop.id == c.id select o.id"
    )]
    [Arguments("from o in Shop join h in Branch on h.id == COUNT where o.id == c.id select h.id")]
    [Arguments("from h in c.branches where COUNT > 0 select h.id")]
    [Arguments("from h in c.branches select { h.id; n = COUNT }")]
    public async Task A_column_of_a_row_of_a_collection_is_a_zone_of_a_column(string rows)
    {
        const string Sales = "count(from s in Sale where (s.sold_at in zone h.tz).date == day)";

        var text = Text(
            $$"""
            query read(day: Date) {
              from c in Shop
              select { c.id; found = ({{rows.Replace("COUNT", Sales)}}) }
            }
            """
        );

        await Assert.That(Count(text, Regex.Escape("::timestamp AT TIME ZONE 'UTC'"))).IsEqualTo(2);
        await Assert.That(Count(text, Regex.Escape("coalesce(date("))).IsEqualTo(1);
    }

    [Test]
    public async Task A_range_is_part_of_what_a_when_leaves_out()
    {
        var text = Text(
            """
            query read(tz: String, day: Date? = null) {
              from s in Sale
              where s.name == tz
              where (s.sold_at in zone tz).date <= day when day
              select s
            }
            """
        );

        // One 'if' holds the condition and, before it closes, its range.
        await Assert
            .That(text)
            .Matches("AS date\\) <= [^}]*AND \"sold_at\" <= [^}]*timestamp AT TIME ZONE 'UTC'\\)");
    }

    [Test]
    public async Task A_day_made_of_the_clock_and_of_parameters_is_a_bound()
    {
        var text = Text(
            """
            query read(tz: String) {
              from s in Sale
              let today = (std::now() in zone tz).date
              where (s.sold_at in zone tz).date == today
              select { s.id; today }
            }
            """
        );

        await Assert.That(text).Contains("\"sold_at\" >= ((");
    }

    [Test]
    public async Task An_update_and_a_delete_are_bounded_too()
    {
        var text = Text(
            """
            mutation close(tz: String, day: Date) { update Sale s where (s.sold_at in zone tz).date == day set { s.name = "x" } }
            mutation drop(tz: String, day: Date) { delete Sale s where (s.sold_at in zone tz).date == day }
            """
        );

        await Assert.That(Count(text, Regex.Escape("::timestamp AT TIME ZONE 'UTC'"))).IsEqualTo(4);
    }

    private static int Count(string text, string pattern) => Regex.Count(text, pattern);

    // As the SQL is, without what C# writes before a quote.
    private static string Text(string units)
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    $$"""
                    module app

                    entity Shop { id: Int @primary; opened: Date; tz: String; branches: List<Branch>(order: id) }
                    entity Branch { id: Int @primary; shop: Shop; tz: String }

                    entity Sale {
                      id: Int @primary
                      name: String
                      sold_at: DateTime
                      paid_at: DateTime?
                      at: LocalDateTime
                      due: Date
                      shop: Shop
                    }

                    {{units}}
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        if (result.Diagnostics.Length > 0)
        {
            throw new System.InvalidOperationException(string.Join("\n", result.Diagnostics));
        }

        return string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()))
            .Replace("\\\"", "\"");
    }
}
