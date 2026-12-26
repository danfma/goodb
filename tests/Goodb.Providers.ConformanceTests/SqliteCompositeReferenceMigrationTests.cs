using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Features 031 and 040 on SQLite: the migrations over references to composite keys. The seats share their row or their
/// column, so that a statement that leaves a part out takes another one.
/// </summary>
public sealed class SqliteCompositeReferenceMigrationTests
{
    private const string Hall = """
        create module hall;
        create @primary(row, column) entity Seat { row: Int; column: Int; }
        create entity Ticket { id: Int @primary; seat: Seat; }
        """;

    private const string Rows = """
        INSERT INTO "hall.seat" ("row", "column") VALUES (1, 1), (1, 2), (2, 1);
        INSERT INTO "hall.ticket" (id, seat_row, seat_column) VALUES (10, 1, 2), (11, 2, 1);
        """;

    private const string Exchange =
        "alter entity Seat { rename row to aside; rename column to row; rename aside to column; }";

    private static async Task<SqliteAppliedDatabase> WithRowsAsync()
    {
        var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Hall);
        await database.ExecuteAsync(Rows);

        return database;
    }

    private static async Task GivesAsync(SqliteAppliedDatabase database, params string[] changes)
    {
        var migrations = changes.Prepend(Hall).ToArray();
        await database.AppliesAsync(migrations);

        await Assert.That(await database.DifferenceAsync(migrations)).IsEmpty();

        await Assert
            .That(await database.RowsAsync("SELECT count(*) FROM pragma_foreign_key_check"))
            .IsEquivalentTo(["0"]);
    }

    [Test]
    [Arguments("alter entity Ticket { rename seat to place; }", "place_row", "place_column")]
    [Arguments("alter entity Seat { rename column to number; }", "seat_row", "seat_number")]
    [Arguments(
        "alter entity Seat { rename row to aside; rename column to row; rename aside to column; }",
        "seat_column",
        "seat_row"
    )]
    [Arguments("alter entity Ticket { add note: String?; }", "seat_row", "seat_column")]
    [Arguments("rename entity Seat to Chair;", "seat_row", "seat_column")]
    public async Task A_change_keeps_the_pairs_of_the_reference(
        string change,
        string row,
        string column
    )
    {
        await using var database = await WithRowsAsync();

        await GivesAsync(database, change);

        await Assert
            .That(
                await database.RowsAsync(
                    $"SELECT id, \"{row}\", \"{column}\" FROM \"hall.ticket\" ORDER BY id"
                )
            )
            .IsEquivalentTo(["10|1|2", "11|2|1"]);
    }

    // The table of the reference is rebuilt before or after that of the key takes its new name.
    [Test]
    [Arguments("alter level: Int @default(2);", "")]
    [Arguments("", "alter level: Int @default(2);")]
    [Arguments("alter level: Int @default(2);", "alter level: Int @default(2);")]
    public async Task A_rebuild_beside_a_renamed_part_keeps_the_rows(string ofSeat, string ofTicket)
    {
        await using var database = await WithRowsAsync();

        await GivesAsync(
            database,
            "alter entity Seat { add level: Int @default(1); } alter entity Ticket { add level: Int @default(1); }",
            $"alter entity Ticket {{ rename id to number; {ofTicket} }} "
                + $"alter entity Seat {{ rename column to number; {ofSeat} }}"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT number, seat_row, seat_number FROM \"hall.ticket\" ORDER BY number"
                )
            )
            .IsEquivalentTo(["10|1|2", "11|2|1"]);
    }

    // The entity that refers is declared first, and is rebuilt before the names of its target change in the same statement.
    // Rows that share a part would hold the key of another seat if its parts were crossed.
    [Test]
    [Arguments(
        "rename row to aside; rename column to row; rename aside to column; alter row: Decimal;",
        "seat_column",
        "seat_row"
    )]
    [Arguments(
        "rename column to number; rename row to column; alter column: Decimal;",
        "seat_column",
        "seat_number"
    )]
    public async Task Names_that_are_passed_around_in_a_rebuild_keep_their_pairs(
        string changes,
        string row,
        string column
    )
    {
        const string Admissions = """
            create module hall;
            create entity Admission { id: Int @primary; seat: Seat; }
            create @primary(row, column) entity Seat { row: Int; column: Int; }
            """;

        var change = $"alter entity Seat {{ {changes} }}";
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Admissions);

        await database.ExecuteAsync(
            """
            INSERT INTO "hall.seat" ("row", "column") VALUES (1, 1), (1, 2), (3, 1);
            INSERT INTO "hall.admission" (id, seat_row, seat_column) VALUES (10, 1, 2), (11, 3, 1);
            """
        );

        await database.AppliesAsync(Admissions, change);

        await Assert.That(await database.DifferenceAsync(Admissions, change)).IsEmpty();

        await Assert
            .That(
                await database.RowsAsync(
                    $"SELECT id, CAST({row} AS INTEGER), CAST({column} AS INTEGER) FROM \"hall.admission\" ORDER BY id"
                )
            )
            .IsEquivalentTo(["10|1|2", "11|3|1"]);
    }

    // The new table takes the name of one that gives it up two statements later, so that all three go as one change, and
    // it is written before the names of the seat are exchanged.
    [Test]
    public async Task A_table_that_comes_with_an_exchange_of_names_refers_to_the_right_parts()
    {
        const string Change = """
            create @table("hall.ticket") entity Pass { id: Int @primary; seat: Seat; }
            alter entity Seat { rename row to aside; rename column to row; rename aside to column; alter row: Decimal; }
            alter @table("hall.old_ticket") entity Ticket;
            """;

        await using var database = await WithRowsAsync();
        await GivesAsync(database, Change);
    }

    // The ticket never follows its seat to the other module: until it drops the reference, the schema has no such key and
    // the database keeps it.
    [Test]
    public async Task A_key_between_two_modules_is_kept_under_the_new_names()
    {
        const string Change = """
            create module theatre;
            rename entity hall.Seat to theatre.Seat;
            alter entity theatre.Seat { rename column to number; }
            alter entity hall.Ticket { add price: Int?; }
            alter entity hall.Ticket { alter price: Decimal?; }
            sql { CREATE TABLE seen AS SELECT "table", "from", "to" FROM pragma_foreign_key_list('hall.ticket'); }
            alter entity hall.Ticket { drop seat; }
            """;

        await using var database = await WithRowsAsync();
        await database.AppliesAsync(Hall, Change);

        await Assert
            .That(await database.RowsAsync("SELECT * FROM seen ORDER BY 1, 2"))
            .IsEquivalentTo(["theatre.seat|seat_number|number", "theatre.seat|seat_row|row"]);
    }

    // A table that refers to itself has its own names when it is made again.
    [Test]
    public async Task A_key_to_its_own_table_is_followed_through_an_exchange_of_names()
    {
        const string Tree = """
            create module hall;
            create @primary(row, column) entity Seat { row: Int; column: Int; beside: Seat?; }
            """;

        const string Change =
            "alter entity Seat { rename row to aside; rename column to row; rename aside to column; alter row: Decimal; }";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Tree);

        await database.ExecuteAsync(
            "INSERT INTO \"hall.seat\" (\"row\", \"column\", beside_row, beside_column) "
                + "VALUES (1, 2, NULL, NULL), (3, 1, 1, 2)"
        );

        await database.AppliesAsync(Tree, Change);

        await Assert.That(await database.DifferenceAsync(Tree, Change)).IsEmpty();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT \"column\", CAST(beside_column AS INTEGER), CAST(beside_row AS INTEGER) FROM \"hall.seat\" ORDER BY 1"
                )
            )
            .IsEquivalentTo(["1|NULL|NULL", "3|1|2"]);
    }

    // A part of a part, whose names both change in the file in which a table is rebuilt.
    [Test]
    public async Task A_key_of_two_levels_is_followed_through_its_renames()
    {
        const string Deep = """
            create module hall;
            create @primary(row, column) entity Seat { row: Int; column: Int; }
            create @primary(seat, day) entity Booking { seat: Seat; day: Int; level: Int @default(1); }
            create entity CheckIn { id: Int @primary; booking: Booking?; }
            """;

        const string Change = """
            alter entity Booking { rename seat to place; alter level: Int @default(2); }
            alter entity Seat { rename row to line; }
            """;

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Deep);

        await database.ExecuteAsync(
            """
            INSERT INTO "hall.seat" ("row", "column") VALUES (1, 2), (2, 1);
            INSERT INTO "hall.booking" (seat_row, seat_column, day) VALUES (1, 2, 3), (2, 1, 3);
            INSERT INTO "hall.check_in" (id, booking_seat_row, booking_seat_column, booking_day) VALUES (7, 1, 2, 3), (8, NULL, NULL, NULL);
            """
        );

        await database.AppliesAsync(Deep, Change);

        await Assert.That(await database.DifferenceAsync(Deep, Change)).IsEmpty();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, booking_place_line, booking_place_column, booking_day FROM \"hall.check_in\" ORDER BY id"
                )
            )
            .IsEquivalentTo(["7|1|2|3", "8|NULL|NULL|NULL"]);
    }

    [Test]
    public async Task A_reference_that_comes_and_goes_leaves_the_rows()
    {
        await using var database = await WithRowsAsync();

        await GivesAsync(
            database,
            "alter entity Ticket { add other: Seat?; }",
            "alter entity Ticket { drop seat; }"
        );

        await Assert
            .That(await database.DataAsync("hall.ticket"))
            .IsEquivalentTo(["10|NULL|NULL", "11|NULL|NULL"]);
    }

    [Test]
    public async Task A_reference_that_is_kept_and_restored_has_its_values()
    {
        await using var database = await WithRowsAsync();

        await GivesAsync(
            database,
            "alter entity Ticket { keep seat; }",
            "alter entity Ticket { restore seat: Seat; }"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, seat_row, seat_column FROM \"hall.ticket\" ORDER BY id"
                )
            )
            .IsEquivalentTo(["10|1|2", "11|2|1"]);
    }

    [Test]
    [Arguments("alter entity Ticket { keep seat; }", "alter entity Ticket { restore seat: Seat; }")]
    [Arguments("keep entity Ticket;", "restore entity Ticket;")]
    public async Task Parts_that_exchange_their_names_and_back_leave_a_kept_reference_its_seats(
        string keep,
        string restore
    )
    {
        await using var database = await WithRowsAsync();

        await GivesAsync(database, keep, Exchange, Exchange, restore);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT t.id, s.\"row\", s.\"column\" FROM \"hall.ticket\" t JOIN \"hall.seat\" s "
                        + "ON s.\"row\" = t.seat_row AND s.\"column\" = t.seat_column ORDER BY t.id"
                )
            )
            .IsEquivalentTo(["10|1|2", "11|2|1"]);
    }

    [Test]
    [Arguments("alter entity Ticket { keep seat; }", "alter entity Ticket { restore seat: Seat; }")]
    [Arguments("keep entity Ticket;", "restore entity Ticket;")]
    public async Task Parts_that_exchanged_their_names_hold_a_kept_reference_back(
        string keep,
        string restore
    )
    {
        await using var database = await WithRowsAsync();
        await database.AppliesAsync(Hall, keep, Exchange);
        var before = await database.EverythingAsync();

        await Assert
            .That(async () => await database.ApplyAsync(Hall, keep, Exchange, restore))
            .Throws<Exception>()
            .WithMessageContaining("parts of the key of Seat were renamed since");

        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    // Each part of the key is there, and no seat has the two.
    [Test]
    public async Task A_block_that_leaves_a_row_without_its_seat_is_refused()
    {
        await using var database = await WithRowsAsync();
        var before = await database.EverythingAsync();

        var report = await database.ApplyAsync(
            Hall,
            "sqlite::sql { INSERT INTO \"hall.ticket\" (id, seat_row, seat_column) VALUES (12, 2, 2) }"
        );

        await Assert.That(report.Refusal?.Message).Contains("\"seat_row\", \"seat_column\"");
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);

        var message = report.Refusal!.Message;
        var query = message[message.IndexOf("SELECT", StringComparison.Ordinal)..];

        await database.ExecuteAsync(
            "PRAGMA foreign_keys = OFF; INSERT INTO \"hall.ticket\" (id, seat_row, seat_column) VALUES (12, 2, 2)"
        );

        await Assert.That(await database.RowsAsync(query)).IsEquivalentTo(["12|2|2"]);
    }

    [Test]
    public async Task A_script_drops_the_key_of_the_reference()
    {
        const string Dropped = "alter entity Ticket { drop seat; }";

        var script = MigrationScript
            .Write(
                SqliteMigrationDatabase.Instance,
                SqliteDirectory(Hall, Dropped).Sequence,
                SqliteAppliedDatabase.ToolVersion,
                allowDestructive: true
            )
            .Script!;

        await using var scripted = SqliteAppliedDatabase.Create();

        await Assert.That(await scripted.RunScriptAsync(script)).IsEmpty();
        await Assert.That(await scripted.DifferenceAsync(Hall, Dropped)).IsEmpty();
    }
}
