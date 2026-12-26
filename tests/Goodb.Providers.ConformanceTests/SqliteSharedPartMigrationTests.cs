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
        create @primary(tenant_id, id) entity Student { id: Int; tenant_id: Int; }
        create entity Enrollment {
          id: Int @primary;
          tenant_id: Int;
          student: Student(tenant_id: tenant_id)?;
        }
        """;

    private const string Rows = """
        INSERT INTO "school.student" (id, tenant_id) VALUES (7, 1), (7, 2), (8, 2);
        INSERT INTO "school.enrollment" (id, tenant_id, student_id) VALUES (10, 1, 7), (11, 2, 7), (12, 1, NULL);
        """;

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
            "alter entity Enrollment { restore student: Student(tenant_id: tenant_id)?; }"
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
            create @unique(tenant_id, id) entity Student { id: Int @primary; tenant_id: Int; }
            create entity Enrollment { id: Int @primary; tenant_id: Int; student: Student; }
            """;

        const string Shared =
            "alter entity Enrollment { alter student: Student(tenant_id: tenant_id); }";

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
            create @primary(tenant_id, {{part}}) entity Student { {{part}}: Int; tenant_id: Int; }
            create @unique(student, term) entity Enrollment {
              id: Int @primary;
              tenant_id: Int;
              term: Int @default(1);
              student: Student(tenant_id: tenant_id);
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
}
