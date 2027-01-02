using System.Globalization;
using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// #472: what the <c>where</c> of an <c>update</c> shows with <c>is not null</c> is there in its <c>set</c>, and in its
/// <c>returning</c> where the <c>set</c> does not write it.
/// </summary>
public sealed class FilterPresenceTests
{
    private const string Schema = """
        module shop
        entity Shop { id: Int @primary }
        entity Order {
          id: Int @primary
          total: Decimal
          label: String
          nick: String?
          low: Decimal?
          shop: Shop?
          other: Shop?
          main: Shop
        }
        extension String { loud { this + "!" } }

        """;

    // The value that is written and the one that is compared are bound apart, as they are of a parameter without '?'.
    [Test]
    [Arguments("Decimal?", "by is not null && ", "$3 IS NOT NULL AND ")]
    [Arguments("Decimal", "", "")]
    public async Task The_SQL_has_no_second_value(string type, string asked, string inSql)
    {
        var sources = Sources(
            $"mutation lower_total(id: Int, by: {type}) {{ update Order o where o.id <= id && {asked}o.total < by "
                + "set { o.total = by } returning o.id }"
        );

        await Assert
            .That(sources)
            .Contains(
                $"UPDATE \"shop\".\"order\" SET \"total\" = $1 WHERE \"id\" <= $2 AND {inSql}\"total\" < $3 RETURNING \"id\""
            );
    }

    [Test]
    [Arguments("by is not null", "o.total = by")]
    [Arguments("o.total > 1 && by is not null", "o.total = by * 2")]
    [Arguments("(o.total > 1 && (by is not null))", "o.total += by")]
    [Arguments("o.low is not null", "o.total = o.low")]
    [Arguments("o.low is not null", "o.total = o.low + 1; o.low = null")]
    [Arguments("o.nick is not null", "o.label = o.nick.loud")]
    [Arguments("o.shop is not null", "o.main = o.shop")]
    [Arguments("o.shop is not null", "o.main.id = o.shop.id")]
    [Arguments("key is not null", "o.main = key")]
    // What was taken before is taken still.
    [Arguments("by is not null", "o.total = by ?? o.total")]
    [Arguments("o.low is not null", "o.total = o.low ?? 1")]
    [Arguments("o.low is not null", "o.total = o.low is null ? 1 : 2")]
    public async Task What_is_shown_is_there_in_the_set(string condition, string set) =>
        await Assert.That(Problems(condition, set)).IsEmpty();

    [Test]
    [Arguments("by is not null || o.id == 1", "o.total = by")]
    [Arguments("!(by is null) && o.id == 1", "o.total = by")]
    [Arguments("by is null && o.id == 1", "o.total = by")]
    [Arguments("o.id == (by is not null ? 1 : 2)", "o.total = by")]
    [Arguments("(by is not null && o.id == 1) || o.id == 2", "o.total = by")]
    [Arguments("o.low is not null || o.id == 1", "o.total = o.low")]
    [Arguments("!(o.low is null)", "o.total = o.low")]
    [Arguments("o.low > 1", "o.total = o.low")]
    [Arguments("o.nick is not null", "o.total = o.low")]
    [Arguments("o.other is not null", "o.main = o.shop")]
    public async Task What_is_not_shown_at_the_top_is_refused(string condition, string set)
    {
        var problems = Problems(condition, set);

        await Assert
            .That(problems)
            .Contains(x => x.StartsWith("ORM065 ", StringComparison.Ordinal));
    }

    // What the 'set' alone reads is asked for in the 'where' too, which has to choose the rows by something else.
    [Test]
    [Arguments("o.id == 1 && by is not null", "o.total = by", true)]
    [Arguments("o.id == 1 && by is not null", "o.total = by * 2 + o.total", true)]
    [Arguments("by is not null", "o.total = by", false)]
    [Arguments("o.id == 1 && by is not null", "o.total = 1", false)]
    [Arguments("o.id == 1 && by is null", "o.low = by", false)]
    [Arguments("o.id == 1 && by is not null && by is null", "o.total = by", false)]
    public async Task A_test_that_only_the_set_needs_stands_beside_one_that_chooses_the_rows(
        string condition,
        string set,
        bool isTaken
    )
    {
        string[] expected = isTaken ? [] : ["ORM071"];

        var ids = Messages(
                $"mutation m(by: Decimal?) {{ update Order o where {condition} set {{ {set} }} }}"
            )
            .Select(x => x[..6]);

        await Assert.That(ids).IsEquivalentTo(expected);
    }

    // The member is as the 'set' left it, whatever the 'where' said of it before.
    [Test]
    [Arguments("o.nick is not null", "o.label = \"x\"", "o.nick", "string")]
    [Arguments("o.nick is not null", "o.nick = null", "o.nick", "string?")]
    [Arguments("o.nick is not null", "o.nick = \"x\"", "o.nick", "string?")]
    [Arguments("o.nick is not null || o.id == 1", "o.label = \"x\"", "o.nick", "string?")]
    [Arguments("o.low is not null", "o.low += 1", "o.low", "decimal?")]
    [Arguments("o.low is not null", "o.total = o.low", "o.low", "decimal")]
    [Arguments("o.shop is not null", "o.label = \"x\"", "o.shop", "ShopKey")]
    [Arguments("o.shop is not null", "o.label = \"x\"", "o.shop.id", "int")]
    [Arguments("o.shop is not null", "o.shop = null", "o.shop", "ShopKey?")]
    [Arguments("o.shop is not null", "o.shop.id = 2", "o.shop.id", "int?")]
    public async Task What_is_returned_is_there_unless_the_set_wrote_it(
        string condition,
        string set,
        string returned,
        string type
    )
    {
        var alone = Sources(
            $"mutation m() {{ update Order o where {condition} set {{ {set} }} returning {returned} }}"
        );

        var inARecord = Sources(
            $"mutation m() {{ update Order o where {condition} set {{ {set} }} returning {{ o.id; {returned} }} }}"
        );

        await Assert
            .That(alone.Replace("global::Goodb.Generated.Shop.", "", StringComparison.Ordinal))
            .Contains($"{type}>> M(");

        if (!returned.EndsWith(".id", StringComparison.Ordinal))
        {
            await Assert.That(inARecord).Contains($"{type} {Pascal(returned)}");
        }
    }

    // A shared column that is written may take the reference away with it.
    [Test]
    public async Task A_reference_is_not_there_after_a_member_that_it_shares_was_written()
    {
        const string schema = """
            module shop
            entity Team { area: Int; code: Int; rules { primary(area, code) } }
            entity Player { id: Int @primary; area: Int?; code: Int?; label: String; team: Team? by (area shared, code shared) }

            """;

        static string Returned(string set) =>
            GeneratedOutput.Sources(
                GeneratedOutput.Run(
                    schema
                        + $"mutation m() {{ update Player p where p.team is not null set {{ {set} }} returning {{ p.id; p.team }} }}"
                )
            );

        await Assert.That(Returned("p.area = null")).Contains("TeamKey? Team");
        await Assert.That(Returned("p.label = \"x\"")).Contains("TeamKey Team");
    }

    [Test]
    public async Task One_value_that_is_there_says_by_itself_whether_there_was_a_row()
    {
        const string unit =
            "mutation m(id: Int) {{ update Order o where o.id == id{0} set {{ o.label = \"x\" }} returning one o.nick }}";

        await Assert
            .That(Messages(string.Format(CultureInfo.InvariantCulture, unit, "")))
            .Contains(x => x.StartsWith("ORM150 ", StringComparison.Ordinal));

        await Assert
            .That(
                Messages(
                    string.Format(CultureInfo.InvariantCulture, unit, " && o.nick is not null")
                )
            )
            .IsEmpty();
    }

    // A function of a value that may be missing is asked for first, and is so still: no statement that was built changes.
    [Test]
    [Arguments("o.nick = o.nick.loud", "o.nick is not null")]
    [Arguments("o.nick = name.loud", "name is not null")]
    [Arguments("o.low = by ?? o.low", "by is not null")]
    [Arguments("o.nick = (o.nick ?? name).loud", "o.nick is not null")]
    [Arguments("o.nick = (name ?? o.nick).loud", "name is not null")]
    public async Task What_was_built_before_has_the_same_SQL(string set, string condition)
    {
        static string Set(string sources)
        {
            var start = sources.IndexOf("UPDATE \"shop\".\"order\" SET", StringComparison.Ordinal);

            return sources[start..sources.IndexOf(" WHERE", start, StringComparison.Ordinal)];
        }

        string With(string where) =>
            Set(
                Sources(
                    $"mutation m(by: Decimal?, name: String?) {{ update Order o where {where} set {{ {set} }} }}"
                )
            );

        await Assert
            .That(With($"{condition} && o.id == 1"))
            .IsEqualTo(With($"({condition} || o.id == 2) && o.id == 1"));
    }

    private static string Pascal(string returned) =>
        char.ToUpperInvariant(returned[2]) + returned[3..];

    private static IReadOnlyList<string> Problems(string condition, string set) =>
        Messages(
            $"mutation m(by: Decimal?, key: Shop?) {{ update Order o where {condition} && o.id > 0 set {{ {set} }} }}"
                .Replace("|| o.id == 1 && o.id > 0", "|| o.id == 1", StringComparison.Ordinal)
                .Replace("|| o.id == 2 && o.id > 0", "|| o.id == 2", StringComparison.Ordinal)
        );

    private static IReadOnlyList<string> Messages(string unit) =>
        [
            .. GeneratedOutput
                .Run(Schema + unit)
                .Diagnostics.Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}"),
        ];

    private static string Sources(string unit) =>
        GeneratedOutput.Sources(GeneratedOutput.Run(Schema + unit));
}
