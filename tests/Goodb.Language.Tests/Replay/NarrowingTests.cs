using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// Outside 'declare', a column takes a type that holds every value it has (031, "Members").
public sealed class NarrowingTests
{
    private const string Shop = """
        create module shop;

        create entity Tag {
          id: String @primary;
        }

        create entity Item {
          id: Int @primary;
          x: String;
          n: Long?;
          tag: Tag?;
        }
        """;

    private const string Hall = """
        create module hall;

        create entity Seat { row: Long; column: Long; rules { primary(row, column); } }
        create entity Stool { row: Int; column: Int; rules { primary(row, column); } }
        create entity Room { id: Int @primary; }

        create entity Ticket {
          id: Int @primary;
          seat: Seat;
          room: Room;
          n: Int;
        }
        """;

    [Test]
    [Arguments(
        "alter entity Item { alter x: Int; }",
        "(1,33): Item.x does not widen from String to Int; write it with 'declare'."
    )]
    [Arguments(
        "alter entity Item { alter n: Int?; }",
        "(1,33): Item.n does not widen from Long to Int; write it with 'declare'."
    )]
    [Arguments(
        "alter entity Item { alter tag: Int?; }",
        "(1,33): Item.tag does not widen from String to Int; write it with 'declare'."
    )]
    [Arguments(
        "create entity Other { id: Int @primary; }\nalter entity Item { alter n: Other?; }",
        "(2,21): Item.n does not widen from Long to Int; write it with 'declare'."
    )]
    public async Task A_type_that_does_not_widen_is_refused(string migration, string said)
    {
        await Assert.That(Replayed.Said(Shop, "module shop;" + migration)).Contains(said);
    }

    [Test]
    public async Task A_kept_column_does_not_come_back_narrower()
    {
        var said = Replayed.Said(
            Shop,
            "module shop;\nalter entity Item { keep x; }",
            "module shop;\nalter entity Item { restore x: Int = 0; }"
        );

        await Assert
            .That(said)
            .Contains("(2,21): Item.x does not widen from String to Int; write it with 'declare'.");
    }

    [Test]
    [Arguments("alter entity Item { alter n: Decimal?; }")]
    [Arguments("alter entity Item { alter tag: String?; }")]
    [Arguments("declare { alter entity Item { alter x: Int; } } run { sql { SELECT 1 } }")]
    public async Task A_widening_and_a_change_in_declare_are_taken(string migration)
    {
        await Assert.That(Replayed.Said(Shop, "module shop;" + migration)).IsEqualTo("");
    }

    // The columns of a key stay with the entity whose key it is, whatever the parts of another one are called (040).
    [Test]
    [Arguments("alter seat: Stool;", "seat")]
    [Arguments("alter seat: Room;", "seat")]
    [Arguments("alter seat: Int;", "seat")]
    [Arguments("alter room: Seat;", "room")]
    [Arguments("alter n: Seat;", "n")]
    public async Task A_member_is_not_held_by_the_columns_of_another_key(
        string change,
        string member
    )
    {
        await Assert
            .That(Replayed.Said(Hall, $"module hall;alter entity Ticket {{ {change} }}"))
            .IsEqualTo(
                $"ORM236 0002(1,35): Ticket.{member} would be held by other columns than it is; write it with 'declare'."
            );
    }

    // In 'changes', LATE is where the entity is created.
    [Test]
    [Arguments("alter seat: Late; LATE", "seat")]
    [Arguments("alter room: Late; LATE", "room")]
    [Arguments("alter n: Late; LATE", "n")]
    [Arguments("alter n: Late; rename n to m; LATE", "m")]
    [Arguments("alter n: Late; rename n to m; alter m: Late?; LATE", "m")]
    [Arguments("alter n: Sooner; alter n: Late; LATE", "n")]
    [Arguments("alter n: Late; alter n: Seat; LATE", "n")]
    [Arguments("alter n: Late; alter n: Late?; LATE", "n")]
    [Arguments("alter room: Late; alter room: Late?; LATE", "room")]
    [Arguments("alter n: Late; LATE alter n: Late?;", "n")]
    [Arguments("alter room: Late; LATE alter room: Late?;", "room")]
    [Arguments("alter n: Late; LATE keep n;", "n")]
    [Arguments("keep n; restore n: Late; LATE", "n")]
    [Arguments("keep n; restore n: Late; alter n: Late?; LATE", "n")]
    public async Task A_member_is_not_held_by_the_key_of_an_entity_that_comes_later(
        string changes,
        string member
    )
    {
        var migration =
            "module hall; alter entity Ticket { "
            + changes.Replace(
                "LATE",
                "} create entity Late { a: Int; b: Int; rules { primary(a, b); } } alter entity Ticket { add note: String?; "
            )
            + " }";

        await Assert
            .That(Replayed.Said(Hall, migration))
            .Contains(
                $"Ticket.{member} would be held by other columns than it is; write it with 'declare'."
            );
    }

    [Test]
    [Arguments("alter entity Ticket { alter seat: Seat?; }")]
    [Arguments("alter entity Ticket { alter room: Room?; }")]
    [Arguments(
        "alter entity Ticket { alter room: Late; } create entity Late { id: Int @primary; }"
    )]
    [Arguments(
        "alter entity Ticket { keep n; restore n: Late?; alter n: Late?; } create entity Late { id: Int @primary; }"
    )]
    [Arguments(
        "alter entity Ticket { alter n: Late; alter n: Int; } create entity Late { a: Int; b: Int; rules { primary(a, b); } }"
    )]
    [Arguments(
        "alter entity Ticket { alter n: Late; drop n; } create entity Late { a: Int; b: Int; rules { primary(a, b); } }"
    )]
    [Arguments(
        "declare { alter entity Ticket { alter n: Late; } create entity Late { a: Int; b: Int; rules { primary(a, b); } } } run { sql { SELECT 1 } }"
    )]
    [Arguments("declare { alter entity Ticket { alter seat: Stool; } } run { sql { SELECT 1 } }")]
    public async Task A_member_that_keeps_its_key_and_a_change_in_declare_are_taken(
        string migration
    )
    {
        await Assert.That(Replayed.Said(Hall, "module hall;" + migration)).IsEqualTo("");
    }

    // 049: the entity that comes later has the name of the one referred to, and is another.
    [Test]
    public async Task A_member_is_not_held_by_the_key_of_a_later_entity_with_the_name_of_its_target()
    {
        const string before =
            "create module other; create entity Late { id: Int @primary; } "
            + "create module hall; create entity Ticket { id: Int @primary; seat: other.Late; }";

        const string change =
            "module hall; alter entity Ticket { alter seat: Late; } "
            + "create entity Late { a: Int; b: Int; rules { primary(a, b); } }";

        await Assert
            .That(Replayed.Said(before, change))
            .Contains(
                "Ticket.seat would be held by other columns than it is; write it with 'declare'."
            );
    }
}
