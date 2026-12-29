using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

/// <summary>
/// Feature 076: a <c>@foreign_key</c> of the migrations follows renames on both sides, stays with a kept column and is
/// removed by what it says.
/// </summary>
public sealed class ForeignKeyReplayTests
{
    private const string School = """
        create module school;
        create @primary(tenant_id, id) entity Student { tenant_id: Int; id: Int; }
        create
        @foreign_key(tenant_id, student_id) -> Student(tenant_id, id)
        entity Booking { id: Int @primary; tenant_id: Int; student_id: Int; }
        """;

    private const string Key = "@foreign_key(tenant_id, student_id) -> Student(tenant_id, id)";

    private const string Constraint =
        "ADD CONSTRAINT \"booking_tenant_id_student_id_fkey\" FOREIGN KEY (\"tenant_id\", \"student_id\") "
        + "REFERENCES \"school\".\"student\" (\"tenant_id\", \"id\")";

    [Test]
    public async Task A_key_of_a_created_entity_is_in_its_table()
    {
        await Assert.That(Sql(School)).Contains(Constraint);
    }

    [Test]
    public async Task A_key_is_added_and_removed_by_what_it_says()
    {
        var added = Sql(School, Alter($"remove {Key}; add {Key};"));
        var removed = Sql(School, Alter($"remove {Key};"));

        await Assert.That(added).Contains(Constraint);
        await Assert.That(removed).DoesNotContain("FOREIGN KEY");
    }

    [Test]
    public async Task A_key_that_is_not_there_cannot_be_removed()
    {
        var said = Replayed.Said(
            School,
            Alter("remove @foreign_key(tenant_id, student_id, on_delete: \"cascade\") -> Student;")
        );

        await Assert.That(said).Contains("Booking has no such '@foreign_key' to remove.");
    }

    [Test]
    public async Task A_key_is_removed_by_its_name()
    {
        var sql = Sql(School, Alter("remove constraint \"booking_tenant_id_student_id_fkey\";"));

        await Assert.That(sql).DoesNotContain("FOREIGN KEY");
    }

    [Test]
    public async Task Renames_of_both_sides_are_followed()
    {
        var sql = Sql(
            School,
            Alter("rename student_id to pupil_id;"),
            "module school; alter entity Student { rename id to number; }",
            "module school; rename entity Student to Pupil;"
        );

        await Assert
            .That(sql)
            .Contains(
                "FOREIGN KEY (\"tenant_id\", \"pupil_id\") REFERENCES \"school\".\"pupil\" (\"tenant_id\", \"number\")"
            );
    }

    [Test]
    public async Task A_renamed_module_of_the_target_is_followed()
    {
        var sql = Sql(
            "create module people; create entity Student { id: Int @primary; }",
            "create module school; create @foreign_key(student_id) -> people.Student "
                + "entity Booking { id: Int @primary; student_id: Int; }",
            "rename module people to persons;"
        );

        await Assert.That(sql).Contains("REFERENCES \"persons\".\"student\" (\"id\")");
    }

    [Test]
    public async Task Two_entities_may_refer_to_each_other()
    {
        var sql = Sql(
            "create module school; "
                + "create @foreign_key(peer_id) -> Right entity Left { id: Int @primary; peer_id: Int?; }\n"
                + "create @foreign_key(peer_id) -> Left entity Right { id: Int @primary; peer_id: Int?; }"
        );

        await Assert.That(sql).Contains("\"left_peer_id_fkey\"");
        await Assert.That(sql).Contains("\"right_peer_id_fkey\"");
    }

    [Test]
    public async Task A_target_that_never_comes_is_refused()
    {
        var said = Replayed.Said(
            "create module school; create @foreign_key(peer_id) -> Nobody "
                + "entity Left { id: Int @primary; peer_id: Int; }"
        );

        await Assert.That(said).Contains("ORM002");
    }

    [Test]
    public async Task The_unique_that_a_key_rests_on_cannot_be_removed_without_it()
    {
        var said = Replayed.Said(
            "create module school; create entity Room { id: Int @primary; code: String @unique; }\n"
                + "create @foreign_key(room) -> Room(code) entity Booking { id: Int @primary; room: String; }",
            "module school; alter entity Room { alter code: String; }"
        );

        await Assert.That(said).Contains("ORM560");
    }

    [Test]
    public async Task A_target_is_not_dropped_while_a_key_refers_to_it()
    {
        var said = Replayed.Said(School, "module school; drop entity Student;");

        await Assert.That(said).Contains("A '@foreign_key' of Booking still refers to Student");
    }

    [Test]
    public async Task A_target_is_not_kept_while_a_key_refers_to_it()
    {
        var said = Replayed.Said(School, "module school; keep entity Student;");

        await Assert.That(said).Contains("refers to Student, which is kept");
    }

    [Test]
    public async Task A_kept_column_holds_its_key()
    {
        var database =
            "create module school; create entity Room { id: Int @primary; }\n"
            + "create @foreign_key(room_id) -> Room entity Booking { id: Int @primary; room_id: Int; }";

        var kept = HeldBy(database, Alter("keep room_id;"));
        var restored = HeldBy(database, Alter("keep room_id;"), Alter("restore room_id: Int?;"));

        var removed = HeldBy(
            database,
            Alter("keep room_id;"),
            Alter("remove constraint \"booking_room_id_fkey\";")
        );

        var dropped = HeldBy(database, Alter("keep room_id;"), Alter("drop room_id;"));

        await Assert.That(kept).IsEqualTo("room_id");
        await Assert.That(restored).IsEqualTo("declared");
        await Assert.That(removed).IsEmpty();
        await Assert.That(dropped).IsEmpty();
    }

    [Test]
    public async Task A_held_key_can_be_removed_by_name_after_its_target_entity_was_kept()
    {
        var database =
            "create module school; create entity Room { id: Int @primary; }\n"
            + "create @foreign_key(room_id) -> Room entity Booking { id: Int @primary; room_id: Int; }";

        var remaining = HeldBy(
            database,
            Alter("keep room_id;"),
            "module school; keep entity Room;",
            Alter("remove constraint \"booking_room_id_fkey\";")
        );

        await Assert.That(remaining).IsEmpty();
    }

    [Test]
    public async Task A_key_over_a_kept_member_and_another_goes_with_it()
    {
        var sql = Sql(School, Alter("keep student_id;"));

        await Assert.That(sql).DoesNotContain("FOREIGN KEY");
    }

    [Test]
    public async Task A_kept_entity_has_no_key_of_its_own()
    {
        var said = Replayed.Said(
            School,
            "module school; keep entity Booking;",
            "module school; keep entity Student;"
        );

        await Assert.That(said).IsEmpty();
    }

    // For each key, the kept member whose column holds it.
    private static string HeldBy(params string[] migrations) =>
        string.Join(
            ",",
            Replayed
                .State(migrations)
                .Modules.SelectMany(x => x.Entities)
                .SelectMany(x => x.ForeignKeys)
                .Select(x => x.Held?.Member ?? "declared")
        );

    private static string Alter(string changes) =>
        $"module school; alter entity Booking {{ {changes} }}";

    private static string Sql(params string[] migrations) =>
        Replayed.Sql(Replayed.State(migrations));
}
