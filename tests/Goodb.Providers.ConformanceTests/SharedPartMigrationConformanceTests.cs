using System;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 040: the migrations over references that share members of their owner, written by hand and by
/// <c>create</c>. Two tenants have a student of the SAME <c>id</c>, so a key that leaves the tenant out accepts what
/// the database must refuse.
/// </summary>
public sealed class SharedPartMigrationConformanceTests
{
    private const string Student =
        "create entity Student { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id); } } ";

    private const string Created =
        "create module school; "
        + Student
        + "create entity Enrollment { id: Int @primary; tenant_id: Int; student: Student by (tenant_id shared, id); }";

    // The student 7 is of the tenant 1, and the student 8 of the tenant 2.
    private const string Rows = """
        sql {
          INSERT INTO school.student (id, tenant_id) VALUES (7, 1), (8, 2);
          INSERT INTO school.enrollment (id, tenant_id, student_id) VALUES (10, 1, 7), (11, 2, 8);
        }
        """;

    // The seat 1-2 and the seat 2-1 are of one hall, so that crossed parts lead to the other one.
    private const string Hall = """
        create module hall;
        create entity Seat { hall: Int; row: Int; column: Int; rules { primary(hall, row, column); } }
        create entity Ticket { id: Int @primary; hall: Int; row: Int; seat: Seat by (SHARED); }
        """;

    private const string Exchange =
        "alter entity Seat { rename row to aside; rename column to row; rename aside to column; }";

    private const string Enrollments = "SELECT * FROM school.enrollment ORDER BY id";

    // A row of the tenant 1 that points at the student of the tenant 2.
    private const string AcrossTenants =
        "INSERT INTO school.enrollment (id, tenant_id, student_id) VALUES (12, 1, 8)";

    [Test]
    public async Task A_shared_reference_refuses_a_row_of_another_tenant()
    {
        await using var database = await AppliesAsync(Created, Rows);

        await Assert.That(async () => await database.ExecuteAsync(AcrossTenants)).ThrowsException();
    }

    [Test]
    public async Task A_reference_added_over_rows_takes_the_key_that_includes_the_tenant()
    {
        await using var database = await AppliesAsync(
            "create module school; "
                + Student
                + "create entity Enrollment { id: Int @primary; tenant_id: Int; }",
            "sql { INSERT INTO school.student (id, tenant_id) VALUES (7, 1), (8, 2); "
                + "INSERT INTO school.enrollment (id, tenant_id) VALUES (10, 1) }",
            "alter entity Enrollment { add student: Student? by (tenant_id shared, id); }"
        );

        await Assert.That(async () => await database.ExecuteAsync(AcrossTenants)).ThrowsException();
    }

    [Test]
    public async Task A_shared_key_created_over_rows_of_another_tenant_is_refused()
    {
        var directory = Directory(
            "create module school; "
                + Student
                + "create entity Enrollment { id: Int @primary; tenant_id: Int; student: Student; }",
            "sql { INSERT INTO school.student (id, tenant_id) VALUES (8, 2); "
                + "INSERT INTO school.enrollment (id, tenant_id, student_id) VALUES (12, 1, 8) }",
            "alter entity Enrollment { alter student: Student by (tenant_id shared, id); }"
        );

        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            directory,
            allowDestructive: true
        );

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM244");
    }

    [Test]
    public async Task A_reference_that_stops_sharing_keeps_its_rows_and_loses_the_tenant_in_the_key()
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            "alter entity Enrollment { alter student: Student; }"
        );

        await Assert
            .That(await database.RowsAsync(Enrollments))
            .IsEquivalentTo(["10|1|7", "11|2|8"]);

        await database.ExecuteAsync(AcrossTenants);
    }

    [Test]
    public async Task A_reference_that_starts_to_share_takes_the_tenant_into_its_key()
    {
        await using var database = await AppliesAsync(
            "create module school; "
                + Student
                + "create entity Enrollment { id: Int @primary; tenant_id: Int; student: Student; }",
            Rows,
            "alter entity Enrollment { alter student: Student by (tenant_id shared, id); }"
        );

        await Assert.That(async () => await database.ExecuteAsync(AcrossTenants)).ThrowsException();
    }

    [Test]
    public async Task A_renamed_member_that_is_shared_stays_in_the_key()
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            "alter entity Enrollment { rename tenant_id to school_id; }"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, school_id, student_id FROM school.enrollment ORDER BY id"
                )
            )
            .IsEquivalentTo(["10|1|7", "11|2|8"]);

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO school.enrollment (id, school_id, student_id) VALUES (12, 1, 8)"
                )
            )
            .ThrowsException();
    }

    [Test]
    public async Task A_renamed_member_of_the_target_stays_in_the_key()
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            "alter entity Student { rename tenant_id to school_id; }",
            "alter entity Enrollment { add day: Int?; }"
        );

        await Assert
            .That(await database.RowsAsync(Enrollments))
            .IsEquivalentTo(["10|1|7|", "11|2|8|"]);

        await Assert.That(async () => await database.ExecuteAsync(AcrossTenants)).ThrowsException();
    }

    [Test]
    public async Task A_kept_shared_reference_leaves_the_shared_column_and_comes_back_to_its_key()
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            "alter entity Enrollment { keep student; }",
            "sql { INSERT INTO school.enrollment (id, tenant_id) VALUES (12, 1) }",
            "alter entity Enrollment { restore student: Student? by (tenant_id shared, id); }"
        );

        await Assert
            .That(string.Join(';', await database.RowsAsync(Enrollments)))
            .IsEqualTo("10|1|7;11|2|8;12|1|");

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "UPDATE school.enrollment SET student_id = 8 WHERE id = 12"
                )
            )
            .ThrowsException();
    }

    [Test]
    [MethodDataSource(typeof(KeptReferenceCases), nameof(KeptReferenceCases.All))]
    public async Task A_kept_reference_by_any_key_comes_back_with_its_rows(KeptReferenceCase kept)
    {
        await using var database = await AppliesAsync(
            kept.Schema,
            $"sql {{ INSERT INTO school.room ({kept.TargetColumns}) VALUES ({kept.TargetRow}); "
                + $"INSERT INTO school.stay (id, tenant_id, {kept.Columns}) VALUES (10, 1, {kept.Held}) }}",
            kept.Change,
            kept.Back
        );

        await Assert
            .That(
                await database.RowsAsync($"SELECT id, tenant_id, {kept.Columns} FROM school.stay")
            )
            .IsEquivalentTo([$"10|1|{kept.Held.Replace(", ", "|", StringComparison.Ordinal)}"]);

        await Assert
            .That(async () => await database.ExecuteAsync("DELETE FROM school.room"))
            .ThrowsException();
    }

    [Test]
    public async Task A_kept_entity_comes_back_with_its_shared_key()
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            "keep entity Enrollment;",
            "sql { SELECT 1 }",
            "restore entity Enrollment;"
        );

        await Assert.That(async () => await database.ExecuteAsync(AcrossTenants)).ThrowsException();
    }

    // The key has one part that is not shared, so that the reference holds one column, named after that part.
    [Test]
    [Arguments("id")]
    [Arguments("number")]
    public async Task A_kept_entity_keeps_the_column_of_a_part_of_the_key(string part)
    {
        await using var database = await AppliesAsync(
            $"create module school; create entity Student {{ {part}: Int; tenant_id: Int; rules {{ primary(tenant_id, {part}); }} }} "
                + $"create entity Enrollment {{ id: Int @primary; tenant_id: Int; student: Student by (tenant_id shared, {part}); }}",
            $"sql {{ INSERT INTO school.student ({part}, tenant_id) VALUES (7, 1), (7, 2); "
                + $"INSERT INTO school.enrollment (id, tenant_id, student_{part}) VALUES (10, 1, 7), (11, 2, 7) }}",
            "keep entity Enrollment;",
            "restore entity Enrollment;"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    $"SELECT id, tenant_id, student_{part} FROM school.enrollment ORDER BY id"
                )
            )
            .IsEquivalentTo(["10|1|7", "11|2|7"]);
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
        await using var database = await AppliedDatabase.CreateAsync();

        var applier = new MigrationApplier(database.DataSource, "1");

        await applier.ApplyAsync(Directory(hall));
        await database.ExecuteAsync(SeatsAndTickets(shared));

        await Assert
            .That(async () => await applier.ApplyAsync(Directory(hall, keep, Exchange, restore)))
            .Throws<Exception>()
            .WithMessageContaining("parts of the key of Seat were renamed since");

        var report = await applier.ApplyAsync(Directory(hall, keep, Exchange, Exchange, restore));

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT t.id, s.hall, s.\"row\", s.\"column\" FROM hall.ticket t JOIN hall.seat s ON s.hall = t.hall "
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

        await using var database = await AppliesAsync(
            hall,
            $"sql {{ {SeatsAndTickets(Shared)} }}",
            "keep entity Ticket;",
            "alter entity Seat { rename hall to venue; }",
            "restore entity Ticket;"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT t.id, s.venue, s.\"row\", s.\"column\" FROM hall.ticket t JOIN hall.seat s "
                        + "ON s.venue = t.hall AND s.\"row\" = t.seat_row AND s.\"column\" = t.seat_column ORDER BY t.id"
                )
            )
            .IsEquivalentTo(["10|5|1|2", "11|5|2|1"]);
    }

    private static string SeatsAndTickets(string shared) =>
        shared.Contains("row shared")
            ? """
                INSERT INTO hall.seat (hall, "row", "column") VALUES (5, 1, 2), (5, 2, 1);
                INSERT INTO hall.ticket (id, hall, "row", seat_column) VALUES (10, 5, 1, 2), (11, 5, 2, 1);
                """
            : """
                INSERT INTO hall.seat (hall, "row", "column") VALUES (5, 1, 2), (5, 2, 1);
                INSERT INTO hall.ticket (id, hall, "row", seat_row, seat_column) VALUES (10, 5, 1, 1, 2), (11, 5, 2, 2, 1);
                """;

    [Test]
    public async Task A_dropped_shared_reference_leaves_the_shared_column()
    {
        await using var database = await AppliesAsync(
            Created,
            Rows,
            "alter entity Enrollment { drop student; }"
        );

        await Assert.That(await database.RowsAsync(Enrollments)).IsEquivalentTo(["10|1", "11|2"]);
    }

    [Test]
    public async Task A_key_of_the_target_that_includes_the_tenant_takes_the_shared_reference()
    {
        await using var database = await AppliesAsync(
            "create module school; "
                + "create entity Student { id: Int; tenant_id: Int; rules { primary(tenant_id, id); } } "
                + "create entity Enrollment { id: Int @primary; tenant_id: Int; student: Student by (tenant_id shared, id); }",
            "sql { INSERT INTO school.student (id, tenant_id) VALUES (7, 1), (7, 2); "
                + "INSERT INTO school.enrollment (id, tenant_id, student_id) VALUES (10, 1, 7), (11, 2, 7) }",
            "alter entity Student { rename tenant_id to school_id; }",
            "alter entity Enrollment { rename tenant_id to campus; rename student to pupil; }"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, campus, pupil_id FROM school.enrollment ORDER BY id"
                )
            )
            .IsEquivalentTo(["10|1|7", "11|2|7"]);

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO school.enrollment (id, campus, pupil_id) VALUES (12, 3, 7)"
                )
            )
            .ThrowsException();
    }

    [Test]
    public async Task What_create_writes_as_a_reference_starts_and_stops_sharing_gives_the_schema()
    {
        const string Target =
            "entity Student { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id); } } ";
        const string Owner = "entity Enrollment { id: Int @primary; tenant_id: Int; ";

        var texts = Authored(
            Target + Owner + "}",
            Target + Owner + "student: Student? by (tenant_id shared, id); }",
            Target + Owner + "student: Student?; }",
            Target + Owner + "student: Student? by (tenant_id shared, id); }",
            Target + Owner + "}"
        );

        await Assert.That(texts[2]).Contains("alter student: Student?;");
        await Assert.That(texts[3]).Contains("alter student: Student? by (tenant_id shared, id);");

        await using var database = await AppliesAsync(texts);
    }

    // The query that finds the rows left without their target has to take the pair, not the identifier alone.
    [Test]
    public async Task What_create_says_of_a_reference_that_comes_back_takes_every_pair()
    {
        const string Target =
            "entity Student { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id); } } ";
        const string Owner = "entity Enrollment { id: Int @primary; tenant_id: Int; ";

        var texts = Authored(
            Target + Owner + "student: Student? by (tenant_id shared, id); }",
            Target + Owner + "}",
            Target + Owner + "student: Student? by (tenant_id shared, id); }"
        );

        await Assert.That(texts[2]).Contains("\"tenant_id\", \"student_id\"");

        await using var database = await AppliesAsync(texts);
    }

    // The reference gets a column for the tenant, which has to be filled from the shared one: only a person can say so.
    [Test]
    public async Task What_create_cannot_write_is_left_to_whoever_writes_the_migration()
    {
        const string Target =
            "entity Student { id: Int; tenant_id: Int; rules { primary(tenant_id, id); } } ";
        const string Owner = "entity Enrollment { id: Int @primary; tenant_id: Int; ";

        var texts = Authored(
            Target + Owner + "student: Student? by (tenant_id shared, id); }",
            Target + Owner + "student: Student?; }"
        );

        await Assert.That(texts[1]).Contains("declare {");
        await Assert.That(texts[1]).Contains("alter student: Student?;");
    }

    // The two types change one statement after the other, and the reference goes on sharing between them.
    [Test]
    public async Task The_type_of_a_shared_member_changes_with_that_of_the_target()
    {
        const string Keyed =
            "create module school; create entity Student { id: Int; tenant_id: Int; rules { primary(tenant_id, id); } } "
            + "create entity Enrollment { id: Int @primary; tenant_id: Int; student: Student by (tenant_id shared, id); }";

        await using var database = await AppliesAsync(
            Keyed,
            "sql { INSERT INTO school.student (id, tenant_id) VALUES (7, 1), (7, 2); "
                + "INSERT INTO school.enrollment (id, tenant_id, student_id) VALUES (10, 1, 7) }",
            "alter entity Student { alter tenant_id: Long; } alter entity Enrollment { alter tenant_id: Long; }"
        );

        await Assert.That(await database.RowsAsync(Enrollments)).IsEquivalentTo(["10|1|7"]);

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO school.enrollment (id, tenant_id, student_id) VALUES (12, 3, 7)"
                )
            )
            .ThrowsException();
    }

    // The key of 'Visit' holds a shared reference, whose columns a reference to it takes.
    [Test]
    [Arguments("visit: Visit;")]
    [Arguments(
        "tenant_id: Int; student: Student by (tenant_id shared, id); visit: Visit by (student shared, code);"
    )]
    [Arguments("owner: Student; visit: Visit;")]
    public async Task A_key_of_a_target_that_holds_a_shared_reference_is_referred_to(string members)
    {
        await using var database = await AppliesAsync(
            "create module school; "
                + Student
                + "create entity Visit "
                + "{ tenant_id: Int; student: Student by (tenant_id shared, id); code: Int; rules { primary(student, code); } } "
                + "create entity Stamp { id: Int @primary; "
                + members
                + " }"
        );
    }

    // The project lets go of both ends at once, and 'create' writes what changes in the target first.
    [Test]
    [Arguments("entity Student { id: Int @primary; tenant_id: Int; }")]
    [Arguments(
        "entity Student { id: Int @primary; tenant_id: Long; rules { unique(tenant_id, id); } }"
    )]
    [Arguments("entity Student { id: Int @primary; }")]
    public async Task An_entity_is_kept_after_its_target_lets_go_of_what_it_shares(string student)
    {
        const string School =
            "entity Student { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id); } } "
            + "entity Enrollment { id: Int @primary; tenant_id: Int; student: Student by (tenant_id shared, id); }";

        var written = Authored(School, student);
        await using var database = await AppliesAsync(written[0], Rows, written[1]);

        await Assert
            .That(await database.RowsAsync(Enrollments))
            .IsEquivalentTo(["10|1|7", "11|2|8"]);
    }

    // The tenant is in the key and the code beside it, so that without the constraint the key alone would name others.
    [Test]
    [Arguments("")]
    [Arguments("entity Enrollment { id: Int @primary; tenant_id: Int; code: Int; }")]
    public async Task A_reference_is_kept_after_a_constraint_beside_the_key_goes(string enrollment)
    {
        const string Pupil =
            "entity Student { id: Int; tenant_id: Int; code: Int; rules { primary(tenant_id, id); } } ";

        const string KeyedPupil =
            "entity Student { id: Int; tenant_id: Int; code: Int; rules { primary(tenant_id, id); unique(tenant_id, id, code); } } ";

        var written = Authored(
            KeyedPupil
                + "entity Enrollment { id: Int @primary; tenant_id: Int; code: Int; "
                + "student: Student by (tenant_id shared, id, code shared); rules { unique(student, id); } }",
            Pupil + enrollment
        );

        await using var database = await AppliesAsync(
            written[0],
            "sql { INSERT INTO school.student (id, tenant_id, code) VALUES (7, 1, 3), (7, 2, 4); "
                + "INSERT INTO school.enrollment (id, tenant_id, code, student_id) VALUES (10, 1, 3, 7), (11, 2, 4, 7) }",
            written[1]
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, tenant_id, code, student_id FROM school.enrollment ORDER BY id"
                )
            )
            .IsEquivalentTo(["10|1|3|7", "11|2|4|7"]);
    }

    // The migration that 'create' writes to each schema of the project in turn.
    private static string[] Authored(params string[] projects)
    {
        var migrations = new List<string>();

        foreach (var project in projects)
        {
            var state = migrations.Count == 0 ? SchemaState.Empty : Replayed([.. migrations]);

            var declared = DeclaredSchema.Read(
                [new SchemaSource("schema/app.goql", "module school; " + project, "snake_case")],
                NamingConvention.SnakeCase
            );

            var plan = MigrationPlanner.Plan(
                state,
                SchemaShape.Of(declared.Modules, NamingConvention.SnakeCase),
                NamingConvention.SnakeCase,
                declared.Extensions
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

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            directory,
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        var final = directory.InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, database.ConnectionString))
            .IsEqualTo(string.Empty);

        return database;
    }
}
