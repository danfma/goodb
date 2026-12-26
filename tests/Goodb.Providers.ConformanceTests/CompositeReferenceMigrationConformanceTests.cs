using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.Provider.PostgreSql;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 040: the migrations over references to composite keys, written by hand and by <c>create</c>. Each applies to
/// a database, which then has what a database made of the last schema at once has.
/// </summary>
public sealed class CompositeReferenceMigrationConformanceTests
{
    private const string Created = """
        create module hall;
        create @primary(row, column) entity Seat { row: Int; column: Int; }
        create entity Ticket { id: Int @primary; seat: Seat; }
        """;

    // The seats share their row or their column, so that a statement that leaves a part out takes another one.
    private const string Rows = """
        sql {
          INSERT INTO hall.seat ("row", "column") VALUES (1, 1), (1, 2), (2, 1);
          INSERT INTO hall.ticket (id, seat_row, seat_column) VALUES (10, 1, 2), (11, 2, 1);
        }
        """;

    private const string Tickets = "SELECT * FROM hall.ticket ORDER BY id";

    private const string Exchange =
        "alter entity Seat { rename row to aside; rename column to row; rename aside to column; }";

    // A key of two levels, with a row that holds all of it.
    private const string Deep = """
        create module hall;
        create entity Hall { id: Int @primary; }
        create @primary(row, column) entity Seat { row: Int; column: Int; }
        create @primary(seat, hall) entity Spot { seat: Seat; hall: Hall; }
        create entity Pass { id: Int @primary; spot: Spot?; }
        sql {
          INSERT INTO hall.hall VALUES (9);
          INSERT INTO hall.seat VALUES (1, 2);
          INSERT INTO hall.spot VALUES (1, 2, 9);
          INSERT INTO hall.pass VALUES (7, 1, 2, 9);
        }
        """;

    [Test]
    public async Task A_first_migration_gives_the_schema()
    {
        await using var database = await AppliesAsync(
            """
            create module app;
            create entity Hall { id: Int @primary; }
            create @primary(row, column) entity Seat { row: Int; column: Int; hall: Hall; }
            create @primary(seat, day) entity Booking { seat: Seat; day: Int; }
            create @unique(seat, day) entity Hold { id: Int @primary; seat: Seat; other: Seat?; day: Int; }
            create entity CheckIn { id: Int @primary; booking: Booking?; }
            """
        );
    }

    [Test]
    public async Task A_reference_declared_before_its_target_gets_its_columns()
    {
        await using var database = await AppliesAsync(
            "create module app; create entity Ticket { id: Int @primary; seat: Seat; } "
                + "sql { SELECT 1 } create @primary(row, column) entity Seat { row: Int; column: Int; }"
        );
    }

    // The entity leaves the project and comes back to it: what 'create' writes for the two keeps every row.
    [Test]
    public async Task What_create_writes_for_an_entity_that_comes_back_keeps_its_rows()
    {
        const string Seat = "@primary(row, column) entity Seat { row: Int; column: Int; } ";

        const string Pass =
            "@unique(seat) entity Pass { id: Int @primary; seat: Seat; other: Seat?; }";

        var written = Authored(Seat + Pass, Seat, Seat + Pass);

        await Assert.That(written[2]).Contains("restore entity Pass;");
        await Assert.That(written[2]).DoesNotContain("drop");

        await using var database = await AppliesAsync(
            written[0],
            "sql { INSERT INTO app.seat VALUES (1, 2); INSERT INTO app.pass VALUES (7, 1, 2, NULL, NULL) }",
            written[1],
            written[2]
        );

        await Assert
            .That(await database.RowsAsync("SELECT * FROM app.pass"))
            .IsEquivalentTo(["7|1|2||"]);
    }

    [Test]
    public async Task A_row_that_refers_to_no_row_is_refused()
    {
        await using var database = await AppliesAsync(Created, Rows);

        // Each part is there, and no seat has the two.
        await Assert
            .That(async () =>
                await database.ExecuteAsync("INSERT INTO hall.ticket VALUES (12, 2, 2)")
            )
            .ThrowsException();
    }

    [Test]
    public async Task A_renamed_reference_takes_its_columns_and_keys_with_it()
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            "alter entity Ticket { rename seat to place; }"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, place_row, place_column FROM hall.ticket ORDER BY id"
                )
            )
            .IsEquivalentTo(["10|1|2", "11|2|1"]);
    }

    [Test]
    public async Task A_renamed_part_of_a_key_renames_the_columns_that_hold_it()
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            "alter entity Seat { rename column to number; }"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, seat_row, seat_number FROM hall.ticket ORDER BY id"
                )
            )
            .IsEquivalentTo(["10|1|2", "11|2|1"]);
    }

    // Each column follows the member of the key that it holds, whatever names are passed around.
    [Test]
    public async Task Parts_of_a_key_that_exchange_their_names_take_their_values_with_them()
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            "alter entity Seat { rename row to aside; rename column to row; rename aside to column; }"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, seat_column, seat_row FROM hall.ticket ORDER BY id"
                )
            )
            .IsEquivalentTo(["10|1|2", "11|2|1"]);
    }

    // The names of the columns differ from those of the members, at both levels of a part of a part.
    [Test]
    public async Task A_part_of_a_part_of_a_key_is_followed_through_its_renames()
    {
        await using var database = await AppliesAsync(
            """
            create module hall;
            create @primary(rowNumber, column) entity Seat { rowNumber: Int; column: Int; }
            create @primary(seat, day) entity Booking { seat: Seat; day: Int; }
            create entity CheckIn { id: Int @primary; booking: Booking; }
            """,
            "sql { INSERT INTO hall.seat (row_number, \"column\") VALUES (1, 2); "
                + "INSERT INTO hall.booking (seat_row_number, seat_column, day) VALUES (1, 2, 3); "
                + "INSERT INTO hall.check_in (id, booking_seat_row_number, booking_seat_column, booking_day) "
                + "VALUES (7, 1, 2, 3) }",
            "alter entity Seat { rename rowNumber to seatNumber; }",
            "alter entity Booking { rename seat to place; }"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, booking_place_seat_number, booking_place_column, booking_day FROM hall.check_in"
                )
            )
            .IsEquivalentTo(["7|1|2|3"]);
    }

    [Test]
    public async Task A_kept_reference_leaves_its_columns_and_comes_back_to_them()
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            "alter entity Ticket { keep seat; }",
            "sql { INSERT INTO hall.ticket (id) VALUES (12) }",
            "alter entity Ticket { restore seat: Seat?; }"
        );

        await Assert
            .That(string.Join(';', await database.RowsAsync(Tickets)))
            .IsEqualTo("10|1|2;11|2|1;12||");
    }

    [Test]
    public async Task A_kept_entity_loses_its_keys_and_comes_back_with_them()
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            "keep entity Ticket;",
            "sql { SELECT 1 }",
            "restore entity Ticket;"
        );

        await Assert.That(await database.RowsAsync(Tickets)).IsEquivalentTo(["10|1|2", "11|2|1"]);
    }

    [Test]
    public async Task A_restore_over_rows_without_their_target_is_refused()
    {
        var directory = Directory(
            Created,
            Rows,
            "alter entity Ticket { keep seat; }",
            "sql { DELETE FROM hall.seat WHERE \"row\" = 2 }",
            "alter entity Ticket { restore seat: Seat; }"
        );

        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        ).ApplyAsync(directory);

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM244");
    }

    // The parts are called as they were when they come back, so that each ticket is of the seat that it was of.
    [Test]
    [Arguments("alter entity Ticket { keep seat; }", "alter entity Ticket { restore seat: Seat; }")]
    [Arguments("keep entity Ticket;", "restore entity Ticket;")]
    public async Task Parts_that_exchange_their_names_and_back_leave_a_kept_reference_its_seats(
        string keep,
        string restore
    )
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            keep,
            Exchange,
            Exchange,
            restore
        );

        await Assert.That(await SeatsByNameAsync(database)).IsEquivalentTo(["10|1|2", "11|2|1"]);
    }

    [Test]
    [Arguments("alter entity Ticket { keep seat; }", "alter entity Ticket { restore seat: Seat; }")]
    [Arguments("keep entity Ticket;", "restore entity Ticket;")]
    public async Task Parts_that_exchanged_their_names_hold_a_kept_reference_back(
        string keep,
        string restore
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var applier = new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        );

        var report = await applier.ApplyAsync(Directory(Created, Rows, keep, Exchange));

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(async () =>
                await applier.ApplyAsync(Directory(Created, Rows, keep, Exchange, restore))
            )
            .Throws<Exception>()
            .WithMessageContaining("parts of the key of Seat were renamed since");

        await Assert.That(await database.RowsAsync(Tickets)).IsEquivalentTo(["10|1|2", "11|2|1"]);
    }

    // The 'run' says what the columns hold: here, that they are those of the same parts under their new names.
    [Test]
    [Arguments("alter entity Ticket { keep seat; }", "alter entity Ticket { restore seat: Seat; }")]
    [Arguments("keep entity Ticket;", "restore entity Ticket;")]
    public async Task A_declare_gives_a_kept_reference_the_new_names_of_its_parts(
        string keep,
        string restore
    )
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            keep,
            Exchange,
            $$"""
            declare { {{restore}} } run {
              sql {
                ALTER TABLE hall.ticket RENAME COLUMN seat_row TO aside;
                ALTER TABLE hall.ticket RENAME COLUMN seat_column TO seat_row;
                ALTER TABLE hall.ticket RENAME COLUMN aside TO seat_column;
                ALTER TABLE hall.ticket ALTER COLUMN seat_row SET NOT NULL, ALTER COLUMN seat_column SET NOT NULL;
                ALTER TABLE hall.ticket ADD CONSTRAINT ticket_seat_column_seat_row_fkey
                  FOREIGN KEY (seat_column, seat_row) REFERENCES hall.seat ("column", "row");
              }
            }
            """
        );

        // What was the row is the column now.
        await Assert.That(await SeatsByNameAsync(database)).IsEquivalentTo(["10|2|1", "11|1|2"]);
    }

    // The columns of the reference are named after the members, so an exchange of '@column' leaves them.
    [Test]
    public async Task A_reference_to_its_own_entity_is_kept_after_its_parts_exchange_their_columns()
    {
        await using var database = await AppliesAsync(
            """
            create module hall;
            create @primary(row, column) entity Seat { row: Int; column: Int; beside: Seat?; }
            sql { INSERT INTO hall.seat VALUES (1, 2, NULL, NULL), (2, 1, 1, 2); }
            """,
            """
            alter entity Seat {
              alter row: Int @column("aside");
              alter column: Int @column("row");
              alter row: Int @column("column");
              keep beside;
            }
            """,
            "alter entity Seat { restore beside: Seat?; }"
        );

        // The member 'row' is in "column".
        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT \"column\", \"row\", beside_row, beside_column FROM hall.seat ORDER BY 1"
                )
            )
            .IsEquivalentTo(["1|2||", "2|1|1|2"]);
    }

    [Test]
    public async Task A_reference_to_its_own_entity_is_kept_before_its_parts_exchange_their_names()
    {
        await using var database = await AppliesAsync(
            """
            create module hall;
            create @primary(row, column) entity Seat { row: Int; column: Int; beside: Seat?; }
            sql { INSERT INTO hall.seat VALUES (1, 2, NULL, NULL), (2, 1, 1, 2); }
            """,
            Exchange.Replace("Seat { ", "Seat { keep beside; "),
            Exchange,
            "alter entity Seat { restore beside: Seat?; }"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT \"row\", \"column\", beside_row, beside_column FROM hall.seat ORDER BY 1"
                )
            )
            .IsEquivalentTo(["1|2||", "2|1|1|2"]);
    }

    [Test]
    public async Task One_file_changes_every_level_of_a_key()
    {
        await using var database = await AppliesAsync(
            Deep,
            """
            alter entity Hall { alter id: Long @primary; rename id to code; }
            alter entity Seat { alter column: Long; rename column to number; }
            alter entity Spot { rename hall to room; rename seat to chair; }
            rename entity Hall to Room;
            alter entity Pass { rename spot to place; }
            """
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, place_chair_row, place_chair_number, place_room_id FROM hall.pass"
                )
            )
            .IsEquivalentTo(["7|1|2|9"]);
    }

    // A reference means an entity and not its name, for the parts of a key too.
    [Test]
    public async Task A_part_of_a_key_stays_with_its_entity_when_another_takes_the_name()
    {
        await using var database = await AppliesAsync(
            Deep,
            "create module stage;",
            """
            rename entity hall.Hall to stage.Hall;
            module hall;
            create entity Hall { name: String @primary; }
            rename entity hall.Seat to stage.Seat;
            rename entity hall.Spot to stage.Spot;
            rename entity hall.Pass to stage.Pass;
            """
        );

        await Assert
            .That(await database.RowsAsync("SELECT * FROM stage.pass"))
            .IsEquivalentTo(["7|1|2|9"]);
    }

    [Test]
    public async Task A_restore_over_half_of_a_key_is_refused()
    {
        var directory = Directory(
            Created,
            Rows,
            "alter entity Ticket { alter seat: Seat?; }",
            "alter entity Ticket { keep seat; }",
            "sql { UPDATE hall.ticket SET seat_row = NULL }",
            "alter entity Ticket { restore seat: Seat?; }"
        );

        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        ).ApplyAsync(directory);

        await Assert
            .That(report.Refusal!.Message)
            .Contains("\"ticket_seat_row_seat_column_check\" does not allow");
    }

    [Test]
    public async Task A_dropped_reference_takes_every_column()
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            "alter entity Ticket { drop seat; }"
        );

        await Assert.That(await database.RowsAsync(Tickets)).IsEquivalentTo(["10", "11"]);
    }

    // The check that keeps the columns together, the 'unique' and a key made of the reference follow it.
    [Test]
    public async Task An_optional_reference_and_a_key_over_one_keep_their_rules()
    {
        await using var database = await AppliesAsync(
            """
            create module hall;
            create @primary(row, column) entity Seat { row: Int; column: Int; }
            create @unique(seat) entity Ticket { id: Int @primary; seat: Seat?; }
            create @primary(seat, day) entity Booking { seat: Seat; day: Int; }
            create entity CheckIn { id: Int @primary; booking: Booking; }
            """,
            "sql { INSERT INTO hall.seat VALUES (1, 1), (1, 2); INSERT INTO hall.booking (seat_row, seat_column, day) VALUES (1, 2, 3); "
                + "INSERT INTO hall.check_in (id, booking_seat_row, booking_seat_column, booking_day) VALUES (1, 1, 2, 3) }",
            "alter entity Ticket { rename seat to place; }",
            "keep entity CheckIn; keep entity Booking;",
            "sql { SELECT 1 }",
            "restore entity Booking; restore entity CheckIn;"
        );

        await Assert
            .That(async () =>
                await database.ExecuteAsync("INSERT INTO hall.ticket (id, place_row) VALUES (1, 1)")
            )
            .ThrowsException();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, booking_seat_row, booking_seat_column, booking_day FROM hall.check_in"
                )
            )
            .IsEquivalentTo(["1|1|2|3"]);
    }

    // The snapshot that the generator registers for the tables of this assembly, and the migration written from it.
    [Test]
    public async Task The_snapshot_of_the_generator_creates_the_tables_and_a_baseline_finds_them()
    {
        var all = SchemaSnapshotRegistry.Current!;

        var seating = all with
        {
            Schemas = ["seating"],
            Tables = [.. all.Tables.Where(x => x.Schema == "seating")],
        };

        var directory = Path.Combine(
            Path.GetTempPath(),
            "goodb_seating_" + Guid.NewGuid().ToString("N")
        );

        try
        {
            MigrationRunner.Create(seating, directory, "init");
            await using var database = await ProviderHarness.CreateEmptyAsync("postgres");
            await using var dataSource = GoodbPostgres.CreateDataSource(database.ConnectionString);

            var applied = await MigrationRunner.ApplyAsync(dataSource, directory);

            await Assert.That(applied.Refusal).IsNull();
            await database.ExecuteAsync("INSERT INTO seating.hall VALUES (1)");

            await database.ExecuteAsync(
                "INSERT INTO seating.seat (\"row\", \"column\", hall_id, label) VALUES (1, 2, 1, 'a'), (2, 1, 1, 'b')"
            );

            await Assert
                .That(async () =>
                    await database.ExecuteAsync(
                        "INSERT INTO seating.ticket (id, seat_row, seat_column) VALUES (1, 1, 1)"
                    )
                )
                .ThrowsException();

            await database.ExecuteAsync("DROP TABLE goodb_migration_history");

            var baseline = await MigrationRunner.BaselineAsync(dataSource, directory);

            await Assert.That(baseline.Refusal).IsNull();
            await Assert.That(baseline.ConstraintsNotFound).IsEmpty();
        }
        finally
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task What_create_writes_for_each_change_of_a_project_gives_the_schema()
    {
        const string Seat = "@primary(row, column) entity Seat { row: Int; column: Int; } ";

        await using var database = await AppliesAsync(
            Authored(
                Seat + "entity Ticket { id: Int @primary; }",
                Seat + "entity Ticket { id: Int @primary; seat: Seat?; }",
                Seat
                    + "@unique(seat, day) entity Ticket { id: Int @primary; seat: Seat?; day: Int?; }",
                Seat + "entity Ticket { id: Int @primary; day: Int?; }",
                Seat
                    + "entity Ticket { id: Int @primary; seat: Seat?; day: Int?; } "
                    + "@primary(seat, day) entity Booking { seat: Seat; day: Int; } "
                    + "entity CheckIn { id: Int @primary; booking: Booking?; }"
            )
        );
    }

    // Each ticket with the seat that its key leads to, by the names of the parts.
    private static async Task<IReadOnlyList<string>> SeatsByNameAsync(AppliedDatabase database) =>
        await database.RowsAsync(
            "SELECT t.id, s.\"row\", s.\"column\" FROM hall.ticket t JOIN hall.seat s "
                + "ON s.\"row\" = t.seat_row AND s.\"column\" = t.seat_column ORDER BY t.id"
        );

    // The migration that 'create' writes to each schema of the project in turn.
    private static string[] Authored(params string[] projects)
    {
        var migrations = new List<string>();

        foreach (var project in projects)
        {
            var state = migrations.Count == 0 ? SchemaState.Empty : Replayed([.. migrations]);

            var declared = DeclaredSchema.Read(
                [new SchemaSource("schema/app.goql", "module app; " + project, "snake_case")],
                NamingConvention.SnakeCase
            );

            var plan = MigrationPlanner.Plan(
                state,
                SchemaShape.Of(declared.Modules, NamingConvention.SnakeCase),
                NamingConvention.SnakeCase
            );

            migrations.Add(plan.Text);
        }

        return [.. migrations];
    }

    private static SchemaState Replayed(string[] texts) =>
        MigrationReplay
            .Run(
                [
                    .. texts.Select(
                        (x, i) => MigrationParser.Parse($"migrations/{i + 1:D4}_m.goml", x)
                    ),
                ],
                NamingConvention.SnakeCase
            )
            .Final;

    // Applies each file to an empty database, and holds what it then has to the schema.
    private static async Task<AppliedDatabase> AppliesAsync(params string[] texts)
    {
        var directory = Directory(texts);
        var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        ).ApplyAsync(directory, allowDestructive: true);

        await Assert.That(report.Refusal?.Message).IsNull();

        var final = directory.InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, database.ConnectionString))
            .IsEqualTo(string.Empty);

        return database;
    }
}
