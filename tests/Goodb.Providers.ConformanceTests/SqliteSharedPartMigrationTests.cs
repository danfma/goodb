using System;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Features 031 and 040 on SQLite: the migrations over a reference that shares a member of its owner. Both tenants have
/// a student with the same number, so that a statement that leaves the tenant out takes the one of the other.
/// </summary>
public sealed class SqliteSharedPartMigrationTests
{
    private const string School = """
        create module school;
        create entity Student { id: Int; tenant_id: Int; rules { primary(tenant_id, id); } }
        create entity Enrollment {
          id: Int @primary;
          tenant_id: Int;
          student: Student? by (tenant_id shared, id);
        }
        """;

    private const string Rows = """
        INSERT INTO "school.student" (id, tenant_id) VALUES (7, 1), (7, 2), (8, 2);
        INSERT INTO "school.enrollment" (id, tenant_id, student_id) VALUES (10, 1, 7), (11, 2, 7), (12, 1, NULL);
        """;

    // The seat 1-2 and the seat 2-1 are of one hall, so that crossed parts lead to the other one.
    private const string Hall = """
        create module hall;
        create entity Seat { hall: Int; row: Int; column: Int; rules { primary(hall, row, column); } }
        create entity Ticket { id: Int @primary; hall: Int; row: Int; seat: Seat by (SHARED); }
        """;

    private const string Exchange =
        "alter entity Seat { rename row to aside; rename column to row; rename aside to column; }";

    private static readonly string[] Enrolled = ["10|1|7", "11|2|7", "12|1|NULL"];

    private static async Task<SqliteAppliedDatabase> WithRowsAsync()
    {
        var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(School);
        await database.ExecuteAsync(Rows);

        return database;
    }

    private static async Task GivesAsync(SqliteAppliedDatabase database, params string[] changes)
    {
        string[] migrations = [School, .. changes];
        await database.AppliesAsync(migrations);

        await Assert.That(await database.DifferenceAsync(migrations)).IsEmpty();

        await Assert
            .That(await database.RowsAsync("SELECT count(*) FROM pragma_foreign_key_check"))
            .IsEquivalentTo(["0"]);
    }

    [Test]
    [Arguments("alter entity Enrollment { rename tenant_id to school; }", "school", "student_id")]
    [Arguments("alter entity Enrollment { rename student to pupil; }", "tenant_id", "pupil_id")]
    [Arguments("alter entity Student { rename tenant_id to school; }", "tenant_id", "student_id")]
    [Arguments("alter entity Student { rename id to number; }", "tenant_id", "student_number")]
    [Arguments(
        "alter entity Student { rename tenant_id to school; } "
            + "alter entity Enrollment { add level: Int @default(1); rename tenant_id to school; }",
        "school",
        "student_id"
    )]
    public async Task A_rename_keeps_the_tenant_in_the_key(
        string change,
        string tenant,
        string student
    )
    {
        await using var database = await WithRowsAsync();

        await GivesAsync(database, change);

        await Assert
            .That(
                await database.RowsAsync(
                    $"SELECT id, {tenant}, {student} FROM \"school.enrollment\" ORDER BY id"
                )
            )
            .IsEquivalentTo(Enrolled);

        // The student 8 is of the other tenant.
        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "PRAGMA foreign_keys = ON; "
                        + $"INSERT INTO \"school.enrollment\" (id, {tenant}, {student}) VALUES (13, 1, 8)"
                )
            )
            .ThrowsException();
    }

    [Test]
    public async Task A_kept_reference_leaves_the_shared_column_and_comes_back()
    {
        await using var database = await WithRowsAsync();

        await GivesAsync(
            database,
            "alter entity Enrollment { keep student; }",
            "alter entity Enrollment { restore student: Student? by (tenant_id shared, id); }"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, tenant_id, student_id FROM \"school.enrollment\" ORDER BY id"
                )
            )
            .IsEquivalentTo(Enrolled);
    }

    [Test]
    [MethodDataSource(typeof(KeptReferenceCases), nameof(KeptReferenceCases.All))]
    public async Task A_kept_reference_by_any_key_comes_back_with_its_rows(KeptReferenceCase kept)
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(kept.Schema);

        await database.ExecuteAsync(
            $"INSERT INTO \"school.room\" ({kept.TargetColumns}) VALUES ({kept.TargetRow}); "
                + $"INSERT INTO \"school.stay\" (id, tenant_id, {kept.Columns}) VALUES (10, 1, {kept.Held})"
        );

        string[] migrations = [kept.Schema, kept.Change, kept.Back];
        await database.AppliesAsync(migrations);

        await Assert.That(await database.DifferenceAsync(migrations)).IsEmpty();

        await Assert
            .That(
                await database.RowsAsync(
                    $"SELECT id, tenant_id, {kept.Columns} FROM \"school.stay\""
                )
            )
            .IsEquivalentTo([$"10|1|{kept.Held.Replace(", ", "|", StringComparison.Ordinal)}"]);

        await Assert
            .That(async () =>
                await database.ExecuteAsync("PRAGMA foreign_keys = ON; DELETE FROM \"school.room\"")
            )
            .ThrowsException();
    }

    [Test]
    public async Task A_dropped_reference_leaves_the_shared_column()
    {
        await using var database = await WithRowsAsync();

        await GivesAsync(database, "alter entity Enrollment { drop student; }");

        await Assert
            .That(await database.DataAsync("school.enrollment"))
            .IsEquivalentTo(["10|1", "11|2", "12|1"]);
    }

    // The database has the student 7 of each tenant, and the row asks for the 8 of the first.
    [Test]
    public async Task A_reference_that_starts_to_share_refuses_the_row_of_another_tenant()
    {
        const string Unshared = """
            create module school;
            create entity Student { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id); } }
            create entity Enrollment { id: Int @primary; tenant_id: Int; student: Student; }
            """;

        const string Shared =
            "alter entity Enrollment { alter student: Student by (tenant_id shared, id); }";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Unshared);

        await database.ExecuteAsync(
            """
            INSERT INTO "school.student" (id, tenant_id) VALUES (7, 1), (8, 2);
            INSERT INTO "school.enrollment" (id, tenant_id, student_id) VALUES (10, 1, 7), (11, 1, 8);
            """
        );

        var before = await database.EverythingAsync();
        var report = await database.ApplyAsync(Unshared, Shared);

        await Assert.That(report.Refusal?.Message).Contains("tenant_id");
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);

        await database.ExecuteAsync("DELETE FROM \"school.enrollment\" WHERE id = 11");
        await database.AppliesAsync(Unshared, Shared);

        await Assert.That(await database.DifferenceAsync(Unshared, Shared)).IsEmpty();
    }

    // The key has one part that is not shared, so that the reference holds one column, named after that part.
    [Test]
    [Arguments("id")]
    [Arguments("number")]
    public async Task A_kept_entity_keeps_the_column_of_a_part_of_the_key(string part)
    {
        var school = $$"""
            create module school;
            create entity Student { {{part}}: Int; tenant_id: Int; rules { primary(tenant_id, {{part}}); } }
            create entity Enrollment {
              id: Int @primary;
              tenant_id: Int;
              term: Int @default(1);
              student: Student by (tenant_id shared, {{part}});

              rules {
                unique(student, term);
              }
            }
            """;

        const string Keep = "keep entity Enrollment;";
        const string Restore = "restore entity Enrollment;";
        var rows = $"SELECT id, tenant_id, student_{part} FROM \"school.enrollment\" ORDER BY id";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(school);

        await database.ExecuteAsync(
            $"""
            INSERT INTO "school.student" ({part}, tenant_id) VALUES (7, 1), (7, 2);
            INSERT INTO "school.enrollment" (id, tenant_id, student_{part}) VALUES (10, 1, 7), (11, 2, 7);
            """
        );

        await database.AppliesAsync(school, Keep);

        await Assert.That(await database.RowsAsync(rows)).IsEquivalentTo(["10|1|7", "11|2|7"]);

        await database.AppliesAsync(school, Keep, Restore);

        await Assert.That(await database.DifferenceAsync(school, Keep, Restore)).IsEmpty();
        await Assert.That(await database.RowsAsync(rows)).IsEquivalentTo(["10|1|7", "11|2|7"]);
    }

    // The reference shares the hall, or the hall and the row: what is left of it, two columns or one, is told by names.
    [Test]
    [Arguments(
        "hall shared, row, column",
        "alter entity Ticket { keep seat; }",
        "alter entity Ticket { restore seat: Seat by (hall shared, row, column); }"
    )]
    [Arguments("hall shared, row, column", "keep entity Ticket;", "restore entity Ticket;")]
    [Arguments(
        "hall shared, row shared, column",
        "alter entity Ticket { keep seat; }",
        "alter entity Ticket { restore seat: Seat by (hall shared, row shared, column); }"
    )]
    [Arguments("hall shared, row shared, column", "keep entity Ticket;", "restore entity Ticket;")]
    public async Task A_kept_reference_that_shares_parts_is_held_back_until_they_have_their_names(
        string shared,
        string keep,
        string restore
    )
    {
        var hall = Hall.Replace("SHARED", shared);
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(hall);
        await database.ExecuteAsync(SeatsAndTickets(shared));

        await Assert
            .That(async () => await database.ApplyAsync(hall, keep, Exchange, restore))
            .Throws<Exception>()
            .WithMessageContaining("parts of the key of Seat were renamed since");

        var report = await database.ApplyAsync(hall, keep, Exchange, Exchange, restore);

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT t.id, s.hall, s.\"row\", s.\"column\" FROM \"hall.ticket\" t JOIN \"hall.seat\" s ON s.hall = t.hall "
                        + $"AND s.\"row\" = t.{(shared.Contains("row shared") ? "\"row\"" : "seat_row")} "
                        + "AND s.\"column\" = t.seat_column ORDER BY t.id"
                )
            )
            .IsEquivalentTo(["10|5|1|2", "11|5|2|1"]);
    }

    // The part that has another name is held by the owner, whose member goes on holding it.
    [Test]
    public async Task A_kept_entity_comes_back_when_only_a_part_that_it_shares_has_another_name()
    {
        const string Shared = "hall shared, row, column";
        var hall = Hall.Replace("SHARED", Shared);

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(hall);
        await database.ExecuteAsync(SeatsAndTickets(Shared));

        string[] migrations =
        [
            hall,
            "keep entity Ticket;",
            "alter entity Seat { rename hall to venue; }",
            "restore entity Ticket;",
        ];

        await database.AppliesAsync(migrations);

        await Assert.That(await database.DifferenceAsync(migrations)).IsEmpty();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT t.id, s.venue, s.\"row\", s.\"column\" FROM \"hall.ticket\" t JOIN \"hall.seat\" s "
                        + "ON s.venue = t.hall AND s.\"row\" = t.seat_row AND s.\"column\" = t.seat_column ORDER BY t.id"
                )
            )
            .IsEquivalentTo(["10|5|1|2", "11|5|2|1"]);
    }

    private static string SeatsAndTickets(string shared) =>
        shared.Contains("row shared")
            ? """
                INSERT INTO "hall.seat" (hall, "row", "column") VALUES (5, 1, 2), (5, 2, 1);
                INSERT INTO "hall.ticket" (id, hall, "row", seat_column) VALUES (10, 5, 1, 2), (11, 5, 2, 1);
                """
            : """
                INSERT INTO "hall.seat" (hall, "row", "column") VALUES (5, 1, 2), (5, 2, 1);
                INSERT INTO "hall.ticket" (id, hall, "row", seat_row, seat_column) VALUES (10, 5, 1, 1, 2), (11, 5, 2, 2, 1);
                """;
}
