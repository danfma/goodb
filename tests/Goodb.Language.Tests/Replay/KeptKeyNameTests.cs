using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// The columns of a kept reference to a key of several are told apart by the names of its parts, so they come back only
// while each part is called as it was (040, "Migrations").
public sealed class KeptKeyNameTests
{
    private const string Hall = """
        create module hall;

        create entity Seat { row: Int; column: Int; beside: Seat?; rules { primary(row, column); } }
        create entity Booking { seat: Seat; day: Int; rules { primary(seat, day); } }
        create entity Room { id: Int @primary; }

        create entity Ticket { id: Int @primary; seat: Seat; room: Room; }
        create entity CheckIn { id: Int @primary; booking: Booking; }
        """;

    private const string Exchange =
        "alter entity Seat { rename row to aside; rename column to row; rename aside to column; }";

    private const string ExchangeOfColumns =
        "alter entity Seat { alter row: Int @column(\"aside\"); alter column: Int @column(\"row\"); "
        + "alter row: Int @column(\"column\"); }";

    private const string Rename = "alter entity Seat { rename row to line; }";
    private const string RenameBack = "alter entity Seat { rename line to row; }";

    private const string KeepSeat = "alter entity Ticket { keep seat; }";
    private const string RestoreSeat = "alter entity Ticket { restore seat: Seat; }";
    private const string KeepTicket = "keep entity Ticket;";
    private const string RestoreTicket = "restore entity Ticket;";
    private const string KeepBooking = "alter entity CheckIn { keep booking; }";
    private const string RestoreBooking = "alter entity CheckIn { restore booking: Booking; }";
    private const string KeepCheckIn = "keep entity CheckIn;";
    private const string RestoreCheckIn = "restore entity CheckIn;";

    [Test]
    [Arguments(KeepSeat, Exchange, RestoreSeat)]
    [Arguments(KeepSeat, ExchangeOfColumns, RestoreSeat)]
    [Arguments(KeepSeat, Rename, RestoreSeat)]
    [Arguments(KeepTicket, Exchange, RestoreTicket)]
    [Arguments(KeepTicket, ExchangeOfColumns, RestoreTicket)]
    [Arguments(KeepTicket, Rename, RestoreTicket)]
    [Arguments(KeepBooking, Exchange, RestoreBooking)]
    [Arguments(KeepBooking, Rename, RestoreBooking)]
    [Arguments(KeepBooking, "alter entity Booking { rename seat to place; }", RestoreBooking)]
    [Arguments(KeepCheckIn, Exchange, RestoreCheckIn)]
    [Arguments(
        "alter entity Seat { keep beside; }",
        Exchange,
        "alter entity Seat { restore beside: Seat?; }"
    )]
    public async Task A_part_that_has_another_name_holds_the_restore_back(
        string keep,
        string change,
        string restore
    )
    {
        await Assert
            .That(Said(keep, change, restore))
            .StartsWith("ORM236 0004(1,")
            .And.Contains("has to take its name again for the restore");
    }

    [Test]
    public async Task The_message_says_what_to_do()
    {
        await Assert
            .That(Said(KeepSeat, Exchange, RestoreSeat))
            .IsEqualTo(
                "ORM236 0004(1,36): Ticket.seat was kept with the columns 'seat_row', 'seat_column', and parts of the "
                    + "key of Seat were renamed since; a part that was renamed has to take its name again for the "
                    + "restore; otherwise drop the member and add it."
            );

        await Assert
            .That(Said(KeepTicket, Exchange, RestoreTicket))
            .IsEqualTo(
                "ORM236 0004(1,29): Ticket.seat was kept with the columns 'seat_row', 'seat_column', and parts of the "
                    + "key of Seat were renamed since; a part that was renamed has to take its name again for the "
                    + "restore; otherwise write 'alter entity Ticket { drop seat; }' above this line."
            );
    }

    [Test]
    [Arguments(KeepSeat, Exchange, Exchange, RestoreSeat)]
    [Arguments(KeepSeat, Rename, RenameBack, RestoreSeat)]
    [Arguments(KeepTicket, Exchange, Exchange, RestoreTicket)]
    [Arguments(KeepTicket, Rename, RenameBack, RestoreTicket)]
    [Arguments(KeepBooking, Exchange, Exchange, RestoreBooking)]
    [Arguments(KeepCheckIn, Rename, RenameBack, RestoreCheckIn)]
    [Arguments(
        KeepTicket,
        "rename entity Seat to Chair;",
        "rename entity Chair to Seat;",
        RestoreTicket
    )]
    public async Task Parts_that_took_their_names_again_let_it_come_back(params string[] changes)
    {
        await Assert.That(Said(changes)).IsEqualTo("");
    }

    // The entity is found under the name that it has when its parts change theirs.
    [Test]
    public async Task A_target_that_was_renamed_is_followed()
    {
        await Assert
            .That(
                Said(
                    KeepSeat,
                    "rename entity Seat to Chair;",
                    Exchange.Replace("Seat", "Chair"),
                    "alter entity Ticket { restore seat: Chair; }"
                )
            )
            .Contains("Ticket.seat was kept with the columns 'seat_row', 'seat_column'");
    }

    // Its own key holds the reference, which cannot be dropped.
    [Test]
    public async Task A_kept_reference_of_a_key_comes_back_in_a_declare()
    {
        await Assert
            .That(
                Said(
                    "keep entity CheckIn; keep entity Booking;",
                    Exchange,
                    "restore entity Booking;"
                )
            )
            .EndsWith("for the restore; otherwise write it with 'declare'.");
    }

    // The columns of the key stay as they are, and those of the reference are named after the members all the same.
    [Test]
    [Arguments(KeepSeat, Exchange, RestoreSeat)]
    [Arguments(KeepTicket, Exchange, RestoreTicket)]
    [Arguments(KeepSeat, Rename, RestoreSeat)]
    public async Task Parts_that_leave_their_columns_in_place_are_followed_too(
        string keep,
        string change,
        string restore
    )
    {
        var pinned = Hall.Replace(
            "row: Int; column: Int;",
            "row: Int @column(\"r\"); column: Int @column(\"c\");"
        );

        await Assert
            .That(Replayed.Said(pinned, keep, change, restore))
            .Contains("parts of the key of Seat were renamed since");
    }

    // Two parts have one column for a moment, 'Column' and 'column': neither is taken for the other after it.
    [Test]
    [Arguments(KeepSeat, RestoreSeat)]
    [Arguments(KeepTicket, RestoreTicket)]
    [Arguments(KeepBooking, RestoreBooking)]
    public async Task Parts_that_share_a_name_on_the_way_are_told_apart(string keep, string restore)
    {
        const string Through =
            "alter entity Seat { rename row to Column; rename column to row; rename Column to column; }";

        await Assert
            .That(Said(keep, Through, restore))
            .Contains("were renamed since; a part that was renamed has to take its name again");

        await Assert.That(Said(keep, Through, Through, restore)).IsEqualTo("");
    }

    // The members exchange their names while they are of no key.
    [Test]
    [Arguments(KeepSeat, RestoreSeat)]
    [Arguments(KeepTicket, RestoreTicket)]
    public async Task Parts_that_leave_the_key_in_a_declare_are_followed(
        string keep,
        string restore
    )
    {
        var redefined =
            "declare { "
            + Exchange
                .Replace("Seat { ", "Seat { remove primary(row, column); ")
                .Replace(" }", " add primary(row, column); }")
            + " } run { sql { SELECT 1 } }";

        await Assert
            .That(Said("alter entity Seat { drop beside; }", keep, redefined, restore))
            .Contains("parts of the key of Seat were renamed since");
    }

    // Another part takes the name of one that is gone, and is not taken for it.
    [Test]
    [Arguments(KeepSeat, RestoreSeat, "drop row; rename column to row; add column: Int;")]
    [Arguments(KeepTicket, RestoreTicket, "drop row; rename column to row; add column: Int;")]
    [Arguments(KeepSeat, RestoreSeat, "drop row; add row: Int;")]
    [Arguments(KeepTicket, RestoreTicket, "drop row; add row: Int;")]
    [Arguments(KeepSeat, RestoreSeat, "rename row to line; add row: Int;")]
    [Arguments(KeepTicket, RestoreTicket, "rename row to line; add row: Int;")]
    public async Task A_part_with_the_name_of_one_that_is_gone_is_not_it(
        string keep,
        string restore,
        string changes
    )
    {
        var redefined =
            $"declare {{ alter entity Seat {{ remove primary(row, column); {changes} add primary(row, column); }} }} "
            + "run { sql { SELECT 1 } }";

        await Assert
            .That(Said("alter entity Seat { drop beside; }", keep, redefined, restore))
            .Contains(
                "parts of the key of Seat are gone since, though others may have their names; "
            );

        await Assert
            .That(
                Said(
                    "alter entity Seat { drop beside; }",
                    keep,
                    redefined,
                    $"declare {{ {restore} }} run {{ sql {{ SELECT 1 }} }}"
                )
            )
            .IsEqualTo("");
    }

    [Test]
    [Arguments(KeepSeat, RestoreSeat)]
    [Arguments(KeepTicket, RestoreTicket)]
    public async Task A_part_in_another_column_has_another_name(string keep, string restore)
    {
        const string Moved = "alter entity Seat { alter row: Int @column(\"line\"); }";
        const string Back = "alter entity Seat { alter row: Int; }";

        await Assert
            .That(Said(keep, Moved, restore))
            .Contains("parts of the key of Seat were renamed since");

        await Assert.That(Said(keep, Moved, Back, restore)).IsEqualTo("");
    }

    [Test]
    [Arguments("rename row to line; keep beside;")]
    [Arguments("rename row to aside; rename column to row; rename aside to column; keep beside;")]
    public async Task A_reference_is_not_kept_after_its_parts_in_one_statement(string changes)
    {
        await Assert
            .That(Said($"alter entity Seat {{ {changes} }}"))
            .Contains(
                "Seat.beside would be kept with the columns of other parts of the key of Seat, which this statement "
                    + "renamed; write 'alter entity Seat { keep beside; }' above it."
            );
    }

    [Test]
    [Arguments("rename row to line;")]
    [Arguments("rename row to aside; rename column to row; rename aside to column;")]
    public async Task A_reference_is_not_restored_before_its_parts_in_one_statement(string changes)
    {
        await Assert
            .That(
                Said(
                    "alter entity Seat { keep beside; }",
                    $"alter entity Seat {{ restore beside: Seat?; {changes} }}"
                )
            )
            .IsEqualTo(
                "ORM236 0003(1,34): Seat.beside would come back to the columns of other parts of the key of Seat, "
                    + "which this statement renames; write 'alter entity Seat { restore beside: …; }' above it."
            );
    }

    [Test]
    [Arguments("rename beside to next; rename row to line;")]
    [Arguments("rename row to line; rename beside to next;")]
    public async Task A_restored_reference_is_followed_through_its_own_name(string changes)
    {
        await Assert
            .That(
                Said(
                    "alter entity Seat { keep beside; }",
                    $"alter entity Seat {{ restore beside: Seat?; {changes} }}"
                )
            )
            .Contains(
                "Seat.next would come back to the columns of other parts of the key of Seat, which this statement "
                    + "renames; write 'alter entity Seat { restore beside: …; }' above it."
            );
    }

    [Test]
    [Arguments("restore beside: Seat?; rename row to line; drop beside;")]
    [Arguments("restore beside: Seat?; drop beside; add beside: Seat?; rename row to line;")]
    [Arguments("restore beside: Seat?; alter row: Int @column(\"line\");")]
    [Arguments("restore beside: Seat?; rename row to line; rename line to row;")]
    public async Task A_restored_reference_that_is_as_it_was_or_gone_is_taken(string changes)
    {
        await Assert
            .That(Said("alter entity Seat { keep beside; }", $"alter entity Seat {{ {changes} }}"))
            .IsEqualTo("");
    }

    [Test]
    [Arguments("keep beside; rename row to line;")]
    [Arguments("rename row to line; rename line to row; keep beside;")]
    [Arguments("alter row: Int @column(\"line\"); keep beside;")]
    [Arguments(
        "alter row: Int @column(\"aside\"); alter column: Int @column(\"row\"); alter row: Int @column(\"column\"); "
            + "keep beside;"
    )]
    [Arguments("keep beside; restore beside: Seat?;")]
    public async Task A_reference_is_kept_beside_the_names_it_had(string changes)
    {
        await Assert.That(Said($"alter entity Seat {{ {changes} }}")).IsEqualTo("");
    }

    [Test]
    [Arguments(KeepSeat, Exchange, RestoreSeat)]
    [Arguments(KeepSeat, Rename, RestoreSeat)]
    [Arguments(KeepTicket, Exchange, RestoreTicket)]
    [Arguments(KeepTicket, Rename, RestoreTicket)]
    public async Task A_declare_says_what_the_columns_hold(
        string keep,
        string change,
        string restore
    )
    {
        await Assert
            .That(Said(keep, change, $"declare {{ {restore} }} run {{ sql {{ SELECT 1 }} }}"))
            .IsEqualTo("");
    }

    // What comes back and is kept again after other changes of the statement is one change of its columns too.
    [Test]
    [Arguments("keep beside;", "restore beside: Seat?; rename note to memo;")]
    [Arguments("keep beside;", "rename note to memo; restore beside: Seat?;")]
    [Arguments("", "rename note to memo; keep beside; restore beside: Seat?;")]
    public async Task A_reference_does_not_come_and_go_around_a_rename_in_one_statement(
        string above,
        string before
    )
    {
        var said = Said(
            $"alter entity Seat {{ add note: String?; {above} }}",
            $"alter entity Seat {{ {before} rename row to aside; rename column to row; rename aside to column; "
                + "keep beside; }"
        );

        await Assert
            .That(said)
            .Contains(
                "Seat.beside would come back to the columns of other parts of the key of Seat"
            );

        // It is said once, though both the 'keep' and the end of the statement find it.
        await Assert.That(said.Split("ORM236").Length).IsEqualTo(2);
    }

    [Test]
    public async Task A_keep_after_its_parts_is_taken_in_a_declare()
    {
        var statement = Exchange.Replace(" }", " keep beside; }");

        await Assert
            .That(Said($"declare {{ {statement} }} run {{ sql {{ SELECT 1 }} }}"))
            .IsEqualTo("");
    }

    [Test]
    [Arguments("alter entity Ticket { keep room; }", "alter entity Ticket { restore room: Room; }")]
    [Arguments(KeepTicket, RestoreTicket)]
    public async Task A_key_of_one_member_is_renamed_as_before(string keep, string restore)
    {
        await Assert
            .That(Said(keep, "alter entity Room { rename id to number; }", restore))
            .IsEqualTo("");
    }

    private static string Said(params string[] changes) =>
        Replayed.Said([Hall, .. changes.Select(x => "module hall; " + x)]);
}
