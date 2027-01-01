using System.Linq;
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

    private const string ByAPart =
        "alter room: Hall? by (code) }; create entity Hall { id: Int @primary; code: KEY }; alter entity Booking { VALUE";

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

    // Both columns are 'text', so that 'apply' takes it, and a database may have run it.
    [Test]
    [Arguments("String(20)? @postgres::column_type(\"text\")")]
    [Arguments("String?")]
    public async Task An_entity_that_comes_later_may_have_a_smaller_size_over_the_same_column(
        string value
    )
    {
        const string hall =
            "create entity Hall { code: String(5) @primary @postgres::column_type(\"text\") }";

        var before = Booking("id: Int @primary; room: " + value, "", "");

        var said = Replayed.Said(before, Altering("alter room: Hall?") + "; " + hall);

        await Assert.That(said).IsEqualTo("");
    }

    // Until the entity comes, the member is judged by the value that it was, and by its column alone.
    [Test]
    [Arguments("Hall", "room: String(5)? @postgres::column_type(\"text\")", "")]
    [Arguments("Hall", "room: Other?", "")]
    [Arguments("Hall", "room: String(5)?", "ORM255")]
    public async Task A_later_alter_does_not_hold_the_value_to_its_size(
        string first,
        string second,
        string code
    )
    {
        const string key = "{ code: String(5) @primary @postgres::column_type(\"text\") }";

        var value = code.Length == 0 ? " @postgres::column_type(\"text\")" : "";
        var before =
            Booking("id: Int @primary; room: String(20)?" + value, "", "")
            + "; create entity Other "
            + key;

        var change =
            Altering($"alter room: {first}?")
            + $"; alter entity Booking {{ alter {second} }}; create entity Hall {key}";

        var said = Replayed.Said(before, change);

        await Assert.That(said.Length == 0 ? "" : said[..6]).IsEqualTo(code);
    }

    // #363: an entity that is there says what size the member has, also while the member waits for the key of it. KEY is that
    // key, and VALUE the value that the member becomes again.
    [Test]
    [Arguments("alter room: Other?; VALUE", "String(20)", "String(5)", "ORM255")]
    [Arguments("alter room: Other?; VALUE", "String(20)", "String(20)", "")]
    [Arguments(
        "keep room }; alter entity Booking { restore room: Other?; VALUE",
        "String(20)",
        "String(5)",
        "ORM255"
    )]
    [Arguments(
        "keep room }; alter entity Booking { restore room: Other?; VALUE",
        "String(20)",
        "String(20)",
        ""
    )]
    [Arguments("alter room: Hall?; alter room: Other?; VALUE", "String(20)", "String(5)", "ORM255")]
    [Arguments("alter room: Hall?; alter room: Other?; VALUE", "String", "String(5)", "ORM255")]
    [Arguments("alter room: Hall?; alter room: Other?; VALUE", "String(5)", "String(5)", "")]
    [Arguments(ByAPart, "String(20)", "String(5)", "ORM255")]
    [Arguments(ByAPart, "String(20)", "String(20)", "")]
    [Arguments(ByAPart, "String(5)", "String(5)", "")]
    [Arguments(ByAPart, "Int", "String(5)", "")]
    public async Task A_value_has_no_smaller_size_than_the_entity_that_it_referred_to(
        string changes,
        string key,
        string size,
        string code
    )
    {
        const string text = " @postgres::column_type(\"text\")";
        var typed = key == "Int" ? "" : text;

        var before =
            Booking($"id: Int @primary; room: String(20)?{text}", "", "")
            + $"; create entity Other {{ code: {key} @primary{typed} }}";

        var change = Altering(changes)
            .Replace("KEY", $"{key}?{typed}")
            .Replace("VALUE", $"alter room: {size}?{text}");

        var said = Replayed.Said(before, change);

        await Assert.That(said.Length == 0 ? "" : said[..6]).IsEqualTo(code);
    }

    // The new declaration says what the member is: nothing is left of what waited for the entity.
    [Test]
    public async Task An_entity_that_is_declared_anew_leaves_no_member_waiting()
    {
        var said = Replayed.Said(
            "create module app; external entity Booking { id: Int @primary; room: Int? }",
            Altering("alter room: Hall?")
                + "; adopt entity Booking { id: Int @primary; room: String? }; "
                + "alter entity Booking { alter room: String? @postgres::column_type(\"varchar\") }"
        );

        await Assert.That(said).IsEqualTo("");
    }

    // The former name of an index is of the columns that its parts have by then, as that of the index is.
    [Test]
    public async Task An_index_is_removed_by_its_former_name_once_a_renamed_part_left_the_key()
    {
        const string desk = "; create entity Desk { a: Int; b: Int; rules { primary(a, b) } }";
        const string members = "id: Int @primary; owner: Room; desk: Desk";

        var before = Booking(members, "index(owner.id, desk.a)", "") + desk;

        var change =
            Altering("alter owner: Int")
            + "; alter entity Desk { rename a to c }; "
            + "declare { alter entity Desk { remove primary(c, b); add primary(b) } } run { sql { SELECT 1 } }; "
            + "alter entity Booking { remove index(name: \"booking_owner_id_desk_c_idx\") }";

        await Assert.That(Replayed.Said(before, change)).IsEqualTo("");
        await Assert
            .That(Replayed.State(before, change).Modules[0].Entities.SelectMany(x => x.Indexes))
            .IsEmpty();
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

        await Assert.That(Rules(value, Declaring(Change))).IsEqualTo(Rules(relation));
        await Assert
            .That(Rules(value, Declaring(Change), removal))
            .IsEqualTo(Rules(relation, removal));
    }

    // The order that 'create' writes for a key that becomes a relation beside a new one.
    [Test]
    public async Task In_a_declare_the_whole_key_becomes_a_relation_beside_a_new_one()
    {
        var said = Replayed.Said(
            Booking("room: Int @primary; note: String", "", ""),
            Declaring("alter room: Room; add id: Int @primary")
        );

        await Assert.That(said).IsEqualTo("");
    }

    // #363: the table that is kept has the columns of the key that there was, and so has the former name of its index.
    [Test]
    public async Task An_index_of_a_kept_entity_is_removed_by_the_former_name_that_it_had()
    {
        const string desk = "; create entity Desk { a: Int; b: Int; rules { primary(a, b) } }";
        const string run = " } run { sql { SELECT 1 } }; ";

        var before =
            Booking("id: Int @primary; owner: Room; desk: Desk", "index(owner.id, desk.a)", "")
            + desk;

        var change =
            Altering("alter owner: Int")
            + "; keep entity Booking; "
            + "declare { alter entity Desk { remove primary(a, b); add primary(a) }"
            + run
            + "declare { alter entity Desk { remove primary(a); add primary(b) }"
            + run
            + "declare { restore entity Booking; "
            + "alter entity Booking { remove index(name: \"booking_owner_id_desk_a_idx\") }"
            + run;

        await Assert.That(Replayed.Said(before, change)).IsEqualTo("");

        await Assert
            .That(Replayed.State(before, change).Modules[0].Entities.SelectMany(x => x.Indexes))
            .IsEmpty();
    }

    // A file may take a rule away by the name that it had before the 'alter', and then has the rules that it says.
    [Test]
    [Arguments("unique(owner.id, day)", "remove unique(owner.id, day)", "")]
    [Arguments(
        "unique(owner.id, day)",
        "remove unique(owner.id, day); add unique(owner, day)",
        "unique(owner, day)"
    )]
    [Arguments(
        "unique(owner.id, day)",
        "add unique(owner, day); remove unique(owner.id, day)",
        "unique(owner, day)"
    )]
    [Arguments(
        "unique(owner.id, day, name: \"one\")",
        "remove unique(owner.id, day, name: \"one\")",
        ""
    )]
    [Arguments("unique(owner.id, day)", "remove constraint \"booking_owner.id_day_key\"", "")]
    [Arguments("index(owner.id, day)", "remove index(name: \"booking_owner_id_day_idx\")", "")]
    [Arguments(
        "index(owner.id, day)",
        "add index(owner, day); remove index(name: \"booking_owner_id_day_idx\")",
        "index(owner, day)"
    )]
    public async Task A_rule_is_removed_by_the_name_that_it_had(
        string rule,
        string changes,
        string left
    )
    {
        const string members = "id: Int @primary; day: Int; ";

        var before = Booking(members + "owner: Room", rule, "");
        var after = Booking(members + "owner: Int", left, "");

        var inOneBlock = Altering("alter owner: Int; " + changes);
        var inTwo = Altering("alter owner: Int") + $"; alter entity Booking {{ {changes} }}";

        await Assert.That(Rules(before, inOneBlock)).IsEqualTo(Rules(after));
        await Assert.That(Rules(before, inTwo)).IsEqualTo(Rules(after));
    }

    [Test]
    public async Task A_rule_is_removed_by_the_name_that_it_had_after_a_rename()
    {
        const string members = "id: Int @primary; day: Int; ";

        var before = Booking(
            members + "owner: Room",
            "unique(owner.id, day); index(owner.id, day)",
            ""
        );

        var change = Altering(
            "alter owner: Int; rename owner to boss; remove unique(boss.id, day); "
                + "remove index(name: \"booking_owner_id_day_idx\")"
        );

        await Assert
            .That(Rules(before, change))
            .IsEqualTo(Rules(Booking(members + "boss: Int", "", "")));
    }

    [Test]
    public async Task A_rule_is_removed_by_the_name_that_it_had_once_the_value_is_a_relation_again()
    {
        const string members = "id: Int @primary; day: Int; owner: Room";

        var change = Altering("alter owner: Int; alter owner: Room; remove unique(owner.id, day)");

        await Assert
            .That(Rules(Booking(members, "unique(owner.id, day)", ""), change))
            .IsEqualTo(Rules(Booking(members, "", "")));
    }

    // The rules are written anew by each of these, and stay the ones that the file names.
    [Test]
    [Arguments("alter owner: Int; alter guest: Int; ", "a")]
    [Arguments("alter guest: Int; alter owner: Int; ", "a")]
    [Arguments(
        "alter owner: Int }; alter entity Desk { rename a to c }; alter entity Booking { ",
        "c"
    )]
    public async Task A_rule_is_removed_by_the_name_that_it_had_whatever_comes_between(
        string changes,
        string part
    )
    {
        const string desk = "; create entity Desk { a: Int; b: Int; rules { primary(a, b) } }";
        const string members = "id: Int @primary; owner: Room; guest: Room; desk: Desk";

        const string rules =
            "unique(owner.id, guest.id); unique(owner.id, desk.a); index(owner.id, guest.id); index(owner.id, desk.a)";

        var removals =
            $"remove unique(owner.id, guest.id); remove unique(owner.id, desk.{part}); "
            + "remove index(name: \"booking_owner_id_guest_id_idx\"); "
            + $"remove index(name: \"booking_owner_id_desk_{part}_idx\")";

        await Assert
            .That(Rules(Booking(members, rules, "") + desk, Altering(changes + removals)))
            .IsEqualTo(
                Rules(
                    Booking(members, "", "") + desk,
                    Altering(changes + "add note: String?; drop note")
                )
            );
    }

    // The other member has a 'unique' of its own, which it keeps or loses as it is written.
    [Test]
    [Arguments("")]
    [Arguments(" @unique")]
    public async Task A_rule_is_removed_by_the_name_that_it_had_after_another_member_became_a_relation(
        string unique
    )
    {
        const string members =
            "id: Int @primary; tenant_id: Int; day: Int; owner: Room; room: String @unique";

        var relation = $"alter owner: Int; alter room: Room by (tenant_id shared, code){unique}; ";

        var before = Booking(members, "unique(owner.id, day); index(owner.id, day)", "");

        var removals =
            "remove unique(owner.id, day); remove index(name: \"booking_owner_id_day_idx\")";

        await Assert
            .That(Rules(before, Altering(relation + removals)))
            .IsEqualTo(
                Rules(Booking(members, "", ""), Altering(relation + "add note: String?; drop note"))
            );
    }

    [Test]
    public async Task Two_rules_of_one_former_name_are_told_apart_by_theirs()
    {
        const string members = "id: Int @primary; day: Int; ";

        var before = Booking(
            members + "owner: Room",
            "unique(owner.id, day, name: \"one\"); unique(owner.id, day, name: \"two\")",
            ""
        );

        var both = Altering("alter owner: Int; remove unique(owner.id, day)");
        var one = Altering("alter owner: Int; remove unique(owner.id, day, name: \"one\")");

        await Assert
            .That(Replayed.Said(before, both))
            .Contains("two 'unique(owner.id, day)', \"one\" and \"two\"; say which with 'name:'");

        await Assert
            .That(Rules(before, one))
            .IsEqualTo(
                Rules(Booking(members + "owner: Int", "unique(owner, day, name: \"two\")", ""))
            );
    }

    [Test]
    public async Task A_primary_key_is_removed_by_the_name_that_it_had()
    {
        const string members = "id: Int; day: Int; ";

        var before = Booking(members + "owner: Room", "primary(owner.id, day)", "");

        var change = Altering(
            "alter owner: Int; remove primary(owner.id, day); add primary(owner, day)"
        );

        await Assert
            .That(Rules(before, change))
            .IsEqualTo(Rules(Booking(members + "owner: Int", "primary(owner, day)", "")));
    }

    // It did so before there were conversions, and a database may have run it.
    [Test]
    [Arguments("unique(HERE, day)")]
    [Arguments("index(HERE, day)")]
    public async Task What_names_the_member_names_the_whole_relation_to_an_entity_that_comes_later(
        string rule
    )
    {
        const string hall =
            "create entity Hall { id: Int @primary; tenant_id: Int; code: String; rules { unique(tenant_id, code) } }";

        const string members = "id: Int @primary; tenant_id: Int; day: Int; ";
        const string relation = "room: Hall by (tenant_id shared, code)";

        var before = Booking(members + "room: String", rule, "room");
        var after = Booking(members + relation, rule, "room") + "; " + hall;

        await Assert
            .That(Rules(before, Altering("alter " + relation) + "; " + hall))
            .IsEqualTo(Rules(after));
    }

    // The later entity has a key from its first statement, and the part that 'by (…)' names only from a later one.
    [Test]
    [Arguments("", "add code: String; add unique(tenant_id, code)", "")]
    [Arguments("", "add code: String }; alter entity Hall { add unique(tenant_id, code)", "")]
    [Arguments("; code: String?", "alter code: String; add unique(tenant_id, code)", "")]
    [Arguments("; code: String?; rules { unique(tenant_id, code) }", "alter code: String", "")]
    [Arguments("", "add code: Int; add unique(tenant_id, code)", "String to Int")]
    [Arguments("; code: Int?", "alter code: Int; add unique(tenant_id, code)", "String to Int")]
    [Arguments("", "add code: String(5); add unique(tenant_id, code)", "varchar(5)")]
    [Arguments("", "add note: String", "code")]
    public async Task A_part_that_comes_later_than_its_entity_is_waited_for(
        string created,
        string added,
        string problem
    )
    {
        const string members = "id: Int @primary; tenant_id: Int; ";
        const string relation = "room: Hall by (tenant_id shared, code)";

        var hall =
            $"create entity Hall {{ id: Int @primary; tenant_id: Int{created} }}; alter entity Hall {{ {added} }}";

        var before = Booking(members + "room: String", "", "");
        var change = Altering("alter " + relation) + "; " + hall;

        if (problem.Length > 0)
        {
            await Assert.That(Replayed.Said(before, change)).Contains(problem);

            return;
        }

        await Assert
            .That(Rules(before, change))
            .IsEqualTo(Rules(Booking(members + relation, "", "") + "; " + hall));
    }

    [Test]
    public async Task A_relation_that_shares_every_part_of_a_later_key_is_refused()
    {
        var before = Booking("id: Int @primary; tenant_id: Int; c: String; room: String", "", "");

        var said = Replayed.Said(
            before,
            Altering("alter room: Hall by (tenant_id shared, code shared with c)")
                + "; create entity Hall { id: Int @primary; tenant_id: Int; code: String; "
                + "rules { unique(tenant_id, code) } }"
        );

        await Assert.That(said).StartsWith("ORM236 0002(");
    }

    // The columns are the same and hold the data, which 'drop' and 'add' would lose.
    [Test]
    [Arguments("room", false)]
    [Arguments("room.code", false)]
    [Arguments("room.code", true)]
    public async Task A_reference_that_was_kept_before_comes_back_in_a_declare(
        string part,
        bool isDeclared
    )
    {
        var before =
            Booking(
                "id: Int @primary; tenant_id: Int; room_code: String",
                "unique(tenant_id, room_code)",
                ""
            )
            + "; create entity Line { id: Int @primary; booking: Booking by (tenant_id, room_code) }";

        var restore = $"alter entity Line {{ restore booking: Booking by (tenant_id, {part}) }}";

        var said = Replayed.Said(
            before,
            "module app; alter entity Line { keep booking }",
            Altering(Change),
            isDeclared
                ? $"module app; declare {{ {restore} }} run {{ sql {{ SELECT 1 }} }}"
                : "module app; " + restore
        );

        if (isDeclared)
        {
            await Assert.That(said).IsEqualTo("");

            return;
        }

        await Assert.That(said).StartsWith("ORM236 0004(");
        await Assert.That(said).Contains("write it with 'declare'");
        await Assert.That(said).DoesNotContain("drop");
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
        "index((lower(room_code) + \"-\"), name: \"ix\")",
        "create function lower(s: String): String = \"lower\"; ",
        "an index with a call"
    )]
    [Arguments(
        "postgres::policy(room_code == session.code)",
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

    // The tables, and the indexes, which are no part of them.
    private static string Rules(params string[] migrations)
    {
        var state = Replayed.State(migrations);

        var indexes = state
            .Modules.SelectMany(x => x.Entities)
            .SelectMany(x => x.Indexes)
            .Select(x => string.Join(",", x.Members.Select(y => y.Name)));

        return Replayed.Sql(state) + "\n" + string.Join("\n", indexes);
    }

    private static string Sql(params string[] migrations) =>
        Replayed.Sql(Replayed.State(migrations));
}
