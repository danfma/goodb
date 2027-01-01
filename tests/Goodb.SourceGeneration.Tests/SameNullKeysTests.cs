using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 101, #339: <c>matched by</c> over a <c>unique</c> whose nulls are the same.</summary>
public sealed class SameNullKeysTests
{
    private const string Same = "unique(room_id, week, distinct_nulls: false);";

    private const string Keep =
        "mutation keep(id: Int, room_id: Int?, week: Int) { insert Menu m matched by m.room_id, m.week "
        + "{ m.id = id; m.room_id = room_id; m.week = week } else keep returning m.id }";

    private const string Update =
        "mutation save(id: Int, room_id: Int?, week: Int, note: String) { update Menu m matched by "
        + "m.room_id == room_id, m.week == week { m.note = note } else insert same { m.id = id } }";

    private const string PlainTarget = "ON CONFLICT (\"room_id\", \"week\")";

    private const string FilledTarget =
        "ON CONFLICT (ifnull(\"room_id\", ''), \"room_id\" IS NULL, \"week\")";

    [Test]
    public async Task The_target_is_the_key_of_the_index_in_each_database()
    {
        var sql = Generated(Same, Update);

        await Assert.That(sql).Contains(PlainTarget + " DO UPDATE");
        await Assert.That(sql).Contains(FilledTarget + " DO UPDATE");
    }

    [Test]
    public async Task The_kept_row_is_read_by_a_condition_that_the_index_answers()
    {
        var sql = Generated(Same, Keep);

        await Assert
            .That(sql)
            .Contains(
                "WHERE (\"room_id\" = $1 OR (\"room_id\" IS NULL AND $1 IS NULL)) AND \"week\" = $2"
            );

        await Assert
            .That(sql)
            .Contains(
                "WHERE (ifnull(\"room_id\", '') = ifnull(@p1, '') AND (\"room_id\" IS NULL) = (@p1 IS NULL)) AND \"week\" = @p2"
            );
    }

    // SQLite searches the index by its own text alone, so the condition has the one of the index.
    [Test]
    public async Task The_kept_row_is_read_by_a_decimal_as_the_index_of_SQLite_holds_it()
    {
        var sql = Generated(
            "unique(price, week, distinct_nulls: false);",
            "mutation keep(id: Int, price: Decimal?, week: Int) { insert Menu m matched by m.price, m.week "
                + "{ m.id = id; m.price = price; m.week = week } else keep returning m.id }"
        );

        const string filled = "ifnull(\"price\", '0') COLLATE goodb_decimal";

        await Assert.That(sql).Contains($"ON CONFLICT ({filled}, \"price\" IS NULL, \"week\")");

        await Assert
            .That(sql)
            .Contains(
                $"WHERE ({filled} = ifnull(@p1, '0') COLLATE goodb_decimal AND (\"price\" IS NULL) = (@p1 IS NULL)) AND"
            );
    }

    // What named a key before names the same one, by the same SQL.
    [Test]
    [Arguments("unique(room_id, week);", "")]
    [Arguments("unique(room_id, week, where: active);", "WHERE \"active\"")]
    public async Task Another_key_over_the_members_comes_first(string other, string condition)
    {
        var alone = Generated(other, Keep);

        var beside = Generated(
            other + " unique(room_id, week, distinct_nulls: false, name: \"beside\");",
            Keep
        );

        await Assert.That(beside).Contains(PlainTarget + " " + condition);
        await Assert.That(beside).DoesNotContain(FilledTarget);
        await Assert.That(StatementOf(beside)).IsEqualTo(StatementOf(alone));
    }

    [Test]
    public async Task Where_picks_the_one_with_that_condition()
    {
        var sql = Generated(
            "unique(room_id, week, where: active); unique(room_id, week, distinct_nulls: false, where: week > 1, name: \"b\");",
            Keep.Replace("m.week {", "m.week where m.week > 1 {")
        );

        await Assert.That(sql).Contains(FilledTarget + " WHERE \"week\" > 1");
    }

    [Test]
    // A required member has no missing value.
    [Arguments(
        Same,
        "mutation f(id: Int, week: Int?) { update Menu m matched by m.room_id == null, m.week == week { m.note = \"\" } else insert same { m.id = id } }",
        "ORM590"
    )]
    [Arguments(
        "unique(room_id, week);",
        "mutation f(id: Int, week: Int) { update Menu m matched by m.room_id == null, m.week == week { m.note = \"\" } else insert same { m.id = id } }",
        "ORM590"
    )]
    [Arguments(
        Same,
        "record R { id: Int; week: Int } mutation f(rows: List<R>) { insert Menu m from r in rows matched by m.room_id, m.week { m.id = r.id; m.week = r.week; m.note = \"n\" } else update same }",
        "ORM582"
    )]
    [Arguments(
        "unique(room_id, week, distinct_nulls: false, where: active);",
        "record R { id: Int; week: Int } mutation f(rows: List<R>) { insert Menu m from r in rows matched by m.room_id, m.week { m.id = r.id; m.room_id = null; m.week = r.week } else keep returning m }",
        "ORM582"
    )]
    [Arguments(
        Same,
        "mutation f(id: Int, week: Int) { insert Menu m matched by m.room_id, m.week where m.active { m.id = id; m.week = week } else discard }",
        "ORM514"
    )]
    [Arguments(
        "unique(room_id, id, distinct_nulls: false);",
        "mutation f(id: Int, week: Int) { insert Menu m matched by m.room_id, m.id { m.id = id; m.week = week } else discard }",
        "ORM093"
    )]
    [Arguments(
        "unique(fold(room_id), week, distinct_nulls: false);",
        "mutation f(id: Int, week: Int) { insert Menu m matched by m.room_id, m.week { m.id = id; m.week = week } else discard }",
        "ORM090"
    )]
    public async Task What_it_cannot_do_is_refused(string rule, string mutation, string code)
    {
        var found = Filled.Diagnostics(Schema(rule), mutation);

        await Assert.That(found.Select(x => x[..6]).Distinct()).IsEquivalentTo([code]);
    }

    [Test]
    public async Task A_list_that_says_that_the_member_is_missing_is_taken()
    {
        var found = Filled.Diagnostics(
            Schema(Same),
            "record R { id: Int; week: Int } mutation f(rows: List<R>) { insert Menu m from r in rows matched by m.room_id, m.week { m.id = r.id; m.room_id = null; m.week = r.week; m.note = \"n\" } else update same }"
        );

        await Assert.That(found).IsEmpty();
    }

    private static string StatementOf(string generated) =>
        string.Join(
            '\n',
            generated
                .Split('\n')
                .Where(x => x.Contains("INSERT INTO") || x.Contains("SELECT"))
                .Where(x => !x.Contains("CREATE"))
        );

    private static string Generated(string rules, string mutation)
    {
        var generated = Filled.Generated(Schema(rules), mutation);

        return generated.Replace("\\\"", "\"").Replace("\"\"", "\"");
    }

    private static string Schema(string rules) =>
        "module app\nfunction fold(value: Int?): Int? = \"abs\"\n"
        + "entity Menu { id: Int @primary; room_id: Int?; week: Int; price: Decimal?; note: String @default(\"\"); active: Bool @default(true)\n"
        + $"rules {{ {rules} }} }}";
}
