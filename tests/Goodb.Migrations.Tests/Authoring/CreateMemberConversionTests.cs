using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// What <c>create</c> writes where a member became a relation over the same column, or a value again (086).
/// </summary>
public class CreateMemberConversionTests
{
    private const string Room =
        "entity Room { id: Int @primary; tenant_id: Int; code: String; nick: String @unique; "
        + "rules { unique(tenant_id, code) } } ";

    private const string Lower = "function lower(s: String): String = \"lower\"; ";

    private const string Relation = "room: Room by (tenant_id shared, code);";

    [Test]
    public async Task A_member_that_became_a_relation_is_renamed_and_altered()
    {
        var text = Second(Booking("room_code: String;"), Booking(Relation));

        await Assert
            .That(text)
            .IsEqualTo(
                """
                module app

                alter entity Booking {
                  rename room_code to room
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  alter room: Room by (tenant_id shared, code)
                }

                """
            );
    }

    [Test]
    public async Task A_relation_that_became_a_value_is_renamed_and_altered()
    {
        var text = Second(Booking(Relation), Booking("room_code: String;"));

        await Assert
            .That(text)
            .IsEqualTo(
                """
                module app

                alter entity Booking {
                  rename room to room_code
                  alter room_code: String
                }

                """
            );
    }

    [Test]
    public async Task A_member_that_keeps_its_name_is_altered_alone()
    {
        var text = Second(Booking("room: String;"), Booking(Relation));

        await Assert.That(text).Contains("  alter room: Room by (tenant_id shared, code)\n");
        await Assert.That(text).DoesNotContain("rename");
        await Assert.That(text).DoesNotContain("declare");
    }

    [Test]
    [Arguments("place: String; room_code: String;", Relation)]
    [Arguments(Relation, "room_code: String;")]
    public async Task A_relation_by_the_primary_key_is_written_the_same(string before, string after)
    {
        const string Keyed =
            "module app; entity Room { tenant_id: Int; code: String; rules { primary(tenant_id, code) } } "
            + "entity Booking { id: Int @primary; tenant_id: Int; ";

        var text = Second(Keyed + before + " }", Keyed + after + " }");

        await Assert.That(text).Contains("\n  rename ");
        await Assert.That(text).DoesNotContain("declare");
        await Assert.That(text).DoesNotContain("todo");
    }

    [Test]
    [Arguments("room_code: Int;", Relation)]
    [Arguments("room_code: String(10);", Relation)]
    [Arguments("place: String;", Relation)]
    [Arguments("room_code: String;", "room: Room by (tenant_id shared, code) @column(\"other\");")]
    [Arguments("room_tenant_id: Int; room_code: String;", "room: Room by (tenant_id, code);")]
    public async Task What_is_not_sure_is_not_written_as_one_member(string before, string after)
    {
        var text = Second(Booking(before), Booking(after));

        await Assert.That(text).DoesNotContain("\n  rename ");
    }

    [Test]
    public async Task One_that_cannot_be_written_keeps_none_of_the_others_from_it()
    {
        var text = Second(
            Booking("first: String; second: String; room_code: String; ", "index(lower(first))")
                .Replace("entity Room", Lower + "entity Room"),
            Booking(
                    "first: Room by (tenant_id shared, code); second: Room by (tenant_id shared, code); "
                        + Relation
                )
                .Replace("entity Room", Lower + "entity Room")
        );

        await Assert.That(text).Contains("  alter second: Room by (tenant_id shared, code)\n");
        await Assert.That(text).Contains("  rename room_code to room\n");
    }

    [Test]
    public async Task A_key_that_is_new_comes_before_the_relation()
    {
        const string Keyless =
            "entity Room { id: Int @primary; tenant_id: Int; code: String; nick: String @unique; } ";

        var text = Second(
            "module app; "
                + Keyless
                + "entity Booking { id: Int @primary; tenant_id: Int; room_code: String; }",
            Booking(Relation)
        );

        await Assert.That(text).Contains("  rename room_code to room\n");

        await Assert
            .That(text.IndexOf("add unique(tenant_id, code)", StringComparison.Ordinal))
            .IsBetween(0, text.IndexOf("rename room_code", StringComparison.Ordinal));
    }

    [Test]
    public async Task An_entity_that_is_new_comes_before_the_relation()
    {
        var text = Second(
            "module app; entity Booking { id: Int @primary; tenant_id: Int; room_code: String; }",
            Booking(Relation)
        );

        await Assert
            .That(text.IndexOf("create entity Room", StringComparison.Ordinal))
            .IsBetween(0, text.IndexOf("rename room_code", StringComparison.Ordinal));
    }

    [Test]
    public async Task An_entity_of_a_new_module_comes_before_the_relation()
    {
        var text = Second(
            "module app; entity Booking { id: Int @primary; tenant_id: Int; room_code: String; }",
            "module app; entity Booking { id: Int @primary; tenant_id: Int; "
                + "room: hotel.Room by (tenant_id shared, code); }",
            "module hotel; " + Room
        );

        await Assert
            .That(text)
            .IsEqualTo(
                """
                create module hotel

                create entity Room {
                  id: Int @primary
                  tenant_id: Int
                  code: String
                  nick: String @unique
                  rules {
                    unique(tenant_id, code)
                  }
                }

                module app

                alter entity Booking {
                  rename room_code to room
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  alter room: hotel.Room by (tenant_id shared, code)
                }

                """
            );
    }

    [Test]
    public async Task What_follows_the_relation_in_its_module_does_not_say_the_module_again()
    {
        var text = Second(
            Booking("room_code: String;"),
            Booking(Relation) + " entity Guest { id: Int @primary; }"
        );

        await Assert.That(text).Contains("  rename room_code to room\n");
        await Assert.That(text).Contains("create entity Guest");
        await Assert.That(text.Split("module app").Length - 1).IsEqualTo(1);
    }

    [Test]
    public async Task What_follows_the_relation_in_another_module_says_its_own()
    {
        var text = Second(
            Booking("room_code: String;"),
            Booking(Relation) + " entity Guest { id: Int @primary; }",
            "module hotel; entity Desk { id: Int @primary; }"
        );

        await Assert.That(text).Contains("  rename room_code to room\n");
        await Assert.That(text).DoesNotContain("declare");

        await Assert
            .That(
                text.Split('\n')
                    .Where(x =>
                        x.Contains("module ")
                        || x.StartsWith("create entity", StringComparison.Ordinal)
                    )
                    .ToArray()
            )
            .IsEquivalentTo([
                "module app",
                "create module hotel",
                "module app",
                "create entity Guest {",
                "module hotel",
                "create entity Desk {",
            ]);
    }

    [Test]
    public async Task A_view_that_reads_the_member_is_written_after_it()
    {
        var text = Second(
            Booking("room_code: String;")
                + " view Place { from b in Booking select { b.id; b.room_code } }",
            Booking(Relation)
                + " view Place { from b in Booking select { b.id; room_code = b.room.code } }"
        );

        await Assert.That(text).Contains("  rename room_code to room\n");
        await Assert.That(text).Contains("alter view Place");
    }

    [Test]
    public async Task What_refers_to_the_member_follows_it()
    {
        const string Line =
            " entity Line { id: Int @primary; booking: Booking by (tenant_id, KEY); }";

        var before = Booking("room_code: String;", "unique(tenant_id, room_code)");
        var after = Booking(Relation, "unique(tenant_id, room.code)");

        var text = Second(
            before + Line.Replace("KEY", "room_code"),
            after + Line.Replace("KEY", "room.code")
        );

        await Assert.That(text).Contains("  rename room_code to room\n");
        await Assert.That(text).DoesNotContain("Line");
        await Assert.That(text).DoesNotContain("unique");
    }

    [Test]
    public async Task Every_change_replays_and_leaves_nothing_for_a_second_create()
    {
        string[] members =
        [
            "room_code: String;",
            "room_code: String?;",
            "room_code: String @unique;",
            "room_code: String @default(\"a\");",
            "room_code: String @check(room_code != \"x\");",
            "room: String;",
            Relation,
            "room: Room? by (tenant_id shared, code);",
            "room: Room by (tenant_id shared, code) @unique;",
            "room: Room by (tenant_id shared, code) @when_deleted(delete);",
            "room_nick: String;",
            "room: Room by (nick);",
        ];

        string[] rules =
        [
            "",
            "unique(id, {0})",
            "index({0}, id)",
            "check({0} != \"x\" || id > 0)",
            "index(id, where: {0} != \"x\")",
        ];

        // The rule stays over the member, comes with the change, or goes with it.
        (string Before, string After)[] changes =
        [
            .. rules.Select(x => (x, x)),
            .. rules.Skip(1).Select(x => ("", x)),
            .. rules.Skip(1).Select(x => (x, "")),
        ];

        var problems =
            from one in members
            from other in members
            from rule in changes
            let before = Booking(one, rule.Before.Replace("{0}", ValueOf(one)))
            let after = Booking(other, rule.After.Replace("{0}", ValueOf(other)))
            let problem = Problem(before, after)
            where problem is not null
            select $"{before}\n=> {after}\n{problem}";

        await Assert.That(problems.Take(5)).IsEmpty();
    }

    // Either way, over the column of the code or over that of the nick.
    private static bool IsOneColumn(string before, string after) =>
        before.Contains(": Room", StringComparison.Ordinal)
            != after.Contains(": Room", StringComparison.Ordinal)
        && IsOfTheNick(before) == IsOfTheNick(after);

    private static bool IsOfTheNick(string schema) =>
        schema.Contains("room_nick", StringComparison.Ordinal)
        || schema.Contains("by (nick)", StringComparison.Ordinal);

    // What names the column of the member in a rule.
    private static string ValueOf(string member)
    {
        var name = member[..member.IndexOf(':')];

        return member.Contains("shared") ? name + ".code" : name;
    }

    private static string Booking(string member, string rule = "") =>
        "module app; "
        + Room
        + $"entity Booking {{ id: Int @primary; tenant_id: Int; {member} "
        + (rule.Length == 0 ? "}" : $"rules {{ {rule} }} }}");

    private static string Second(string before, params string[] after)
    {
        var first = Schemas.Created([], before);

        return Schemas.Created([first], after);
    }

    private static string? Problem(string before, string after)
    {
        if (new[] { before, after }.FirstOrDefault(x => Schemas.Project(x).HasErrors) is { } wrong)
        {
            return "Not a schema: " + wrong;
        }

        var rounds = new CreateRounds();

        var problem = new List<string> { before, after }
            .Select(x => rounds.Create(Schemas.Project(x)))
            .FirstOrDefault(x => x is not null);

        if (problem is not null || rounds.Migrations.Count < 2)
        {
            return problem;
        }

        var text = rounds.Migrations[1];

        return
            IsOneColumn(before, after)
            && (text.Contains("keep ") || text.Contains("declare") || text.Contains("add room"))
            ? "Not written as one member:\n" + text
            : null;
    }
}
