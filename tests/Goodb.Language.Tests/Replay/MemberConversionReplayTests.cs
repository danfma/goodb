using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

/// <summary>
/// Feature 086: a member that becomes a relation over the same column, and a relation that becomes a member again, are
/// what a schema that declared them so from the start gives.
/// </summary>
public sealed class MemberConversionReplayTests
{
    private const string Room =
        "create module app; create entity Room { id: Int @primary; tenant_id: Int; code: String; nick: String @unique; "
        + "rules { unique(tenant_id, code) } }; ";

    private const string Change =
        "rename room_code to room; alter room: Room by (tenant_id shared, code)";

    private const string WayBack = "rename room to room_code; alter room_code: String";

    // In the rules, HERE is what names the column of the member.
    [Test]
    [Arguments("id: Int @primary; ", "")]
    [Arguments("id: Int @primary; ", "unique(HERE, id)")]
    [Arguments("id: Int @primary; ", "unique(tenant_id, HERE, name: \"one\")")]
    [Arguments("id: Int @primary; ", "index(HERE desc, id)")]
    [Arguments("id: Int @primary; ", "index(id, where: HERE != \"x\")")]
    [Arguments("id: Int @primary; ", "check(HERE != \"x\")")]
    [Arguments("", "primary(tenant_id, HERE)")]
    [Arguments("", "primary(HERE, tenant_id)")]
    public async Task What_names_the_member_goes_on_naming_its_column(string key, string rule)
    {
        var value = Booking(key + "tenant_id: Int; room_code: String", rule, "room_code");

        var relation = Booking(
            key + "tenant_id: Int; room: Room by (tenant_id shared, code)",
            rule,
            "room.code"
        );

        await Assert.That(Sql(value, Altering(Change))).IsEqualTo(Sql(relation));
        await Assert.That(Sql(relation, Altering(WayBack))).IsEqualTo(Sql(value));
    }

    [Test]
    [Arguments("room: String", "alter room: Room by (tenant_id shared, code)")]
    [Arguments(
        "room_code: String",
        "rename room_code to room; alter room: Room? by (tenant_id shared, code)"
    )]
    [Arguments(
        "room_code: String?",
        "rename room_code to room; alter room: Room? by (tenant_id shared, code)"
    )]
    [Arguments(
        "place: String",
        "rename place to room; alter room: Room by (tenant_id shared, code)"
    )]
    public async Task The_relation_is_the_one_that_is_written(string member, string change)
    {
        var written = change[(change.IndexOf("alter ", System.StringComparison.Ordinal) + 6)..];

        var before = Booking("id: Int @primary; tenant_id: Int; " + member, "", "");
        var after = Booking("id: Int @primary; tenant_id: Int; " + written, "", "");

        await Assert.That(Sql(before, Altering(change))).IsEqualTo(Sql(after));
    }

    [Test]
    public async Task A_reference_by_the_member_follows_it()
    {
        const string line =
            "; create entity Line { id: Int @primary; booking: Booking by (tenant_id, KEY) }";

        const string members = "id: Int @primary; tenant_id: Int; ";

        var value =
            Booking(members + "room_code: String", "unique(tenant_id, HERE)", "room_code")
            + line.Replace("KEY", "room_code");

        var relation =
            Booking(
                members + "room: Room by (tenant_id shared, code)",
                "unique(tenant_id, HERE)",
                "room.code"
            ) + line.Replace("KEY", "room.code");

        await Assert.That(Sql(value, Altering(Change))).IsEqualTo(Sql(relation));
        await Assert.That(Sql(relation, Altering(WayBack))).IsEqualTo(Sql(value));
    }

    [Test]
    [Arguments("room_code: Int", Change, "Int")]
    [Arguments(
        "room_code: String",
        "rename room_code to room; alter room: Room by (tenant_id, code)",
        "one column of its own"
    )]
    [Arguments(
        "room_code: String; c: String",
        "rename room_code to room; alter room: Room by (tenant_id shared, code shared with c)",
        "one column of its own"
    )]
    public async Task Another_column_or_another_type_is_refused(
        string members,
        string change,
        string problem
    )
    {
        var before = Booking("id: Int @primary; tenant_id: Int; " + members, "", "");

        var said = Replayed.Said(before, Altering(change));

        await Assert.That(said).StartsWith("ORM236 0002(");
        await Assert.That(said).Contains(problem);
    }

    [Test]
    [Arguments("room: String", "room: Hall by (tenant_id shared, code)", "")]
    [Arguments("room: String", "room: Hall by (tenant_id, code)", "ORM236")]
    [Arguments("room: String", "room: Hall by (tenant_id shared, code shared with c)", "ORM236")]
    [Arguments("room: Two", "room: Hall by (tenant_id shared, code)", "ORM236")]
    [Arguments("room: Room", "room: Hall by (tenant_id shared, code)", "ORM236")]
    public async Task An_entity_that_comes_later_is_judged_by_what_the_member_was(
        string member,
        string relation,
        string code
    )
    {
        var before =
            Room
            + "create entity Two { a: Int; b: Int; rules { primary(a, b) } }; "
            + $"create entity Booking {{ id: Int @primary; tenant_id: Int; c: String; {member} }}";

        const string later =
            "; create entity Hall { a: Int; tenant_id: Int; code: String; "
            + "rules { primary(tenant_id, a); unique(tenant_id, code) } }";

        var said = Replayed.Said(before, Altering("alter " + relation) + later);

        await Assert.That(said.Length == 0 ? "" : said[..6]).IsEqualTo(code);
    }

    // In 'relation', the key of the entity that comes later is of the type KEY.
    [Test]
    [Arguments("String", "Hall by (tenant_id shared, code)", "Int", "ORM236")]
    [Arguments("String", "Hall by (code)", "Int", "ORM236")]
    [Arguments("String", "Hall", "Int", "ORM236")]
    [Arguments("Long", "Hall by (tenant_id shared, code)", "Int", "ORM236")]
    [Arguments("Int", "Hall by (tenant_id shared, code)", "Long", "")]
    [Arguments("String", "Hall by (tenant_id shared, code)", "String(5)", "ORM255")]
    [Arguments("String(20)", "Hall by (tenant_id shared, code)", "String(5)", "ORM255")]
    [Arguments("String(5)", "Hall by (tenant_id shared, code)", "String(20)", "")]
    [Arguments(
        "String",
        "Hall by (tenant_id shared, code)",
        "String @postgres::column_type(\"citext\")",
        "ORM255"
    )]
    public async Task An_entity_that_comes_later_is_judged_as_one_that_is_there(
        string value,
        string relation,
        string key,
        string code
    )
    {
        var before = Booking("id: Int @primary; tenant_id: Int; room: " + value, "", "");
        var change = $"alter entity Booking {{ alter room: {relation} }}";

        var hall = relation.Contains("by")
            ? $"id: Int @primary; tenant_id: Int; code: {key} @unique; rules {{ unique(tenant_id, code) }}"
            : $"id: {key} @primary";

        var created = $"create entity Hall {{ {hall} }}";
        var late = Replayed.Said(before, $"module app; {change}; {created}");
        var early = Replayed.Said(before, $"module app; {created}; {change}");

        await Assert.That(late.Length == 0 ? "" : late[..6]).IsEqualTo(code);
        await Assert.That(MessageOf(late)).IsEqualTo(MessageOf(early));
    }

    // LATE is where the entity is created. The member is judged by the value that it was at the start.
    [Test]
    [Arguments("alter room: Hall; rename room to place; LATE", "String to Int")]
    [Arguments("alter room: Hall; alter room: Hall?; LATE", "String to Int")]
    [Arguments("alter room: Hall; alter room: Int; LATE", "String to Int")]
    [Arguments("alter room: Hall; alter room: Room; LATE", "String to Int")]
    public async Task What_happens_until_the_entity_comes_does_not_hide_the_value(
        string changes,
        string problem
    )
    {
        var written = changes.Replace(
            "LATE",
            "}; create entity Hall { id: Int @primary }; alter entity Booking { add note: String?"
        );

        var said = Replayed.Said(
            Booking("id: Int @primary; tenant_id: Int; room: String", "", ""),
            Altering(written)
        );

        await Assert.That(said).StartsWith("ORM236 0002(");
        await Assert.That(said).Contains(problem);
    }

    // What a file gave before there were conversions stays: a database may have run it, and a later file may remove it.
    [Test]
    [Arguments("unique(HERE, day)", "unique(room, day)")]
    [Arguments("index(HERE, day)", "index(name: \"booking_tenant_id_room_code_day_idx\")")]
    public async Task In_a_declare_what_names_the_member_names_the_whole_relation(
        string rule,
        string removed
    )
    {
        const string members = "id: Int @primary; tenant_id: Int; day: Int; ";

        var value = Booking(members + "room_code: String", rule, "room_code");
        var relation = Booking(members + "room: Room by (tenant_id shared, code)", rule, "room");
        var removal = Altering("remove " + removed);

        await Assert.That(Sql(value, Declaring(Change))).IsEqualTo(Sql(relation));
        await Assert.That(Sql(value, Declaring(Change), removal)).IsEqualTo(Sql(relation, removal));
    }

    [Test]
    public async Task In_a_declare_the_whole_key_becomes_a_relation()
    {
        var before = Booking("room_nick: String @primary; tenant_id: Int", "", "");

        var said = Replayed.Said(
            before,
            Declaring("rename room_nick to room; alter room: Room by (nick)")
        );

        await Assert.That(said).IsEqualTo("");
    }

    [Test]
    public async Task The_whole_key_stays_a_value_where_the_entity_comes_later()
    {
        var before = Booking("hall: Int @primary", "", "");

        var said = Replayed.Said(
            before,
            Altering("alter hall: Hall") + "; create entity Hall { id: Int @primary }"
        );

        await Assert.That(said).Contains("the whole primary key");
    }

    [Test]
    public async Task A_member_that_another_relation_shares_stays_a_value()
    {
        var before = Booking(
            "id: Int @primary; tenant_id: Int; room_code: String; "
                + "other: Room by (tenant_id shared, code shared with room_code)",
            "",
            ""
        );

        var said = Replayed.Said(before, Altering(Change));

        await Assert.That(said).StartsWith("ORM236 0002(");
        await Assert.That(said).Contains("'other' shares it");
    }

    [Test]
    public async Task A_relation_to_its_own_entity_is_followed()
    {
        const string members = "id: Int @primary; tenant_id: Int; code: String; ";
        const string rule = "unique(tenant_id, code); index(HERE, id)";

        var value = Booking(members + "parent_code: String?", rule, "parent_code");

        var relation = Booking(
            members + "parent: Booking? by (tenant_id shared, code)",
            rule,
            "parent.code"
        );

        var change = Altering(
            "rename parent_code to parent; alter parent: Booking? by (tenant_id shared, code)"
        );

        await Assert.That(Sql(value, change)).IsEqualTo(Sql(relation));
    }

    [Test]
    public async Task The_whole_primary_key_stays_a_value()
    {
        var before = Booking("room_nick: String @primary; tenant_id: Int", "", "");

        var said = Replayed.Said(
            before,
            Altering("rename room_nick to room; alter room: Room by (nick)")
        );

        await Assert.That(said).StartsWith("ORM236 0002(");
        await Assert.That(said).Contains("the whole primary key");
        await Assert.That(said).Contains("Room by (nick shared with room)");
    }

    [Test]
    [Arguments(
        "index(lower(room_code))",
        "create function lower(s: String): String = \"lower\"; ",
        "an index with a call"
    )]
    [Arguments(
        "postgres::policy(room_code == session::code)",
        "create session code: String; ",
        "a policy"
    )]
    public async Task A_rule_that_reads_no_part_of_a_relation_keeps_the_member_a_value(
        string rule,
        string declared,
        string named
    )
    {
        var before = Booking("id: Int @primary; tenant_id: Int; room_code: String", rule, "")
            .Replace("create entity Room", declared + "create entity Room");

        var said = Replayed.Said(before, Altering(Change));

        await Assert.That(said).StartsWith("ORM236 0002(");
        await Assert.That(said).Contains(named);
    }

    private static string Booking(string members, string rule, string here)
    {
        var rules = rule.Length == 0 ? "" : $"; rules {{ {rule.Replace("HERE", here)} }}";

        return Room + $"create entity Booking {{ {members}{rules} }}";
    }

    private static string Altering(string changes) =>
        $"module app; alter entity Booking {{ {changes} }}";

    private static string Declaring(string changes) =>
        $"module app; declare {{ alter entity Booking {{ {changes} }} }} run {{ sql {{ SELECT 1 }} }}";

    // Without the place, which is that of the 'alter'.
    private static string MessageOf(string said) =>
        said[(said.IndexOf("): ", System.StringComparison.Ordinal) + 1)..];

    private static string Sql(params string[] migrations) =>
        Replayed.Sql(Replayed.State(migrations));
}
