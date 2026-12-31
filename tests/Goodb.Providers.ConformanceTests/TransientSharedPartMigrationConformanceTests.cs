using System;
using Goodb.Migrations.Applying;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 040 on both databases: migrations that pass through a state in which a reference does not fit its target.
/// Each applies, over the rows that there are, and gives the tables of a database made of the last schema at once.
/// </summary>
public sealed class TransientSharedPartMigrationConformanceTests
{
    private const string Beside = """
        create module school
        create entity Tenant { id: Int @primary }
        create entity Region { id: Int @primary }
        create entity Student { id: Int @primary; tenant: Tenant; rules { unique(tenant, id) } }
        create entity Enrollment { id: Int @primary; tenant: Tenant; student: Student by (tenant shared, id) }
        """;

    private const string InTheKey = """
        create module school
        create entity Tenant { id: Int @primary }
        create entity Region { id: Int @primary }
        create entity Student { id: Int; tenant: Tenant; rules { primary(tenant, id) } }
        create entity Enrollment { id: Int @primary; tenant: Tenant; student: Student by (tenant shared, id) }
        """;

    private const string Rows = """
        postgres::sql {
          INSERT INTO school.tenant VALUES (1);
          INSERT INTO school.region VALUES (1);
          INSERT INTO school.student (id, tenant_id) VALUES (7, 1);
          INSERT INTO school.enrollment (id, tenant_id, student_id) VALUES (10, 1, 7);
        }
        sqlite::sql {
          INSERT INTO "school.tenant" VALUES (1);
          INSERT INTO "school.region" VALUES (1);
          INSERT INTO "school.student" (id, tenant_id) VALUES (7, 1);
          INSERT INTO "school.enrollment" (id, tenant_id, student_id) VALUES (10, 1, 7);
        }
        """;

    private const string BothSides = """
        module school
        alter entity Student { alter tenant: Region }
        alter entity Enrollment { alter tenant: Region }
        """;

    private const string Rooms = """
        create module app
        create entity Room { id: Int @primary }

        """;

    private const string Booking = """
        create entity Booking { id: Int @primary; room: Room by (code); rules { index(room, id) } }
        alter entity Room { add code: String @unique }
        """;

    [Test]
    [Arguments(Beside)]
    [Arguments(InTheKey)]
    public async Task PostgreSql_changes_a_shared_part_on_both_sides(string school) =>
        await AppliesOnPostgreSqlAsync(
            "SELECT id, tenant_id, student_id FROM school.enrollment",
            "10|1|7",
            school,
            Rows,
            BothSides
        );

    [Test]
    [Arguments(Beside)]
    [Arguments(InTheKey)]
    public async Task Sqlite_changes_a_shared_part_on_both_sides(string school) =>
        await AppliesOnSqliteAsync(
            "SELECT id, tenant_id, student_id FROM \"school.enrollment\"",
            "10|1|7",
            school,
            Rows,
            BothSides
        );

    // What the database has of the reference is not forgotten by SQL that runs between the two statements.
    [Test]
    [Arguments(Beside)]
    [Arguments(InTheKey)]
    public async Task SQL_between_the_two_sides_leaves_the_reference_as_it_is(string school)
    {
        const string Between = """
            module school
            alter entity Student { alter tenant: Region }
            sql { SELECT 1 }
            alter entity Enrollment { alter tenant: Region }
            """;

        await AppliesOnPostgreSqlAsync(
            "SELECT id, tenant_id, student_id FROM school.enrollment",
            "10|1|7",
            school,
            Rows,
            Between
        );

        await AppliesOnSqliteAsync(
            "SELECT id, tenant_id, student_id FROM \"school.enrollment\"",
            "10|1|7",
            school,
            Rows,
            Between
        );
    }

    [Test]
    [Arguments(Beside)]
    [Arguments(InTheKey)]
    public async Task A_declare_between_the_two_sides_leaves_the_reference_as_it_is(string school)
    {
        const string Declared = """
            module school
            alter entity Student { alter tenant: Region }
            declare { alter entity Tenant { add name: String? } } run {
              postgres::sql { ALTER TABLE school.tenant ADD COLUMN name text }
              sqlite::sql { ALTER TABLE "school.tenant" ADD COLUMN name TEXT }
            }
            alter entity Enrollment { alter tenant: Region }
            """;

        await AppliesOnPostgreSqlAsync(
            "SELECT id, tenant_id, student_id FROM school.enrollment",
            "10|1|7",
            school,
            Rows,
            Declared
        );

        await AppliesOnSqliteAsync(
            "SELECT id, tenant_id, student_id FROM \"school.enrollment\"",
            "10|1|7",
            school,
            Rows,
            Declared
        );
    }

    // A person changes the reference itself: the SQL of the 'declare' drops its keys and adds them.
    [Test]
    [Arguments(Beside)]
    [Arguments(InTheKey)]
    public async Task A_declare_makes_the_second_side(string school)
    {
        const string Declared = """
            module school
            alter entity Student { alter tenant: Region }
            declare { alter entity Enrollment { alter tenant: Region } } run {
              postgres::sql {
                ALTER TABLE school.enrollment
                  DROP CONSTRAINT enrollment_tenant_id_fkey,
                  DROP CONSTRAINT enrollment_tenant_id_student_id_fkey;
                ALTER TABLE school.enrollment
                  ADD CONSTRAINT enrollment_tenant_id_fkey
                    FOREIGN KEY (tenant_id) REFERENCES school.region (id),
                  ADD CONSTRAINT enrollment_tenant_id_student_id_fkey
                    FOREIGN KEY (tenant_id, student_id) REFERENCES school.student (tenant_id, id);
              }
              sqlite::sql {
                CREATE TABLE "school.enrollment_new" (
                  "id" INTEGER NOT NULL PRIMARY KEY,
                  "tenant_id" INTEGER NOT NULL,
                  "student_id" INTEGER NOT NULL,
                  CONSTRAINT "enrollment_tenant_id_fkey"
                    FOREIGN KEY ("tenant_id") REFERENCES "school.region" ("id"),
                  CONSTRAINT "enrollment_tenant_id_student_id_fkey"
                    FOREIGN KEY ("tenant_id", "student_id") REFERENCES "school.student" ("tenant_id", "id")
                );
                INSERT INTO "school.enrollment_new" SELECT "id", "tenant_id", "student_id" FROM "school.enrollment";
                DROP TABLE "school.enrollment";
                ALTER TABLE "school.enrollment_new" RENAME TO "school.enrollment";
              }
            }
            """;

        await AppliesOnPostgreSqlAsync(
            "SELECT id, tenant_id, student_id FROM school.enrollment",
            "10|1|7",
            school,
            Rows,
            Declared
        );

        await AppliesOnSqliteAsync(
            "SELECT id, tenant_id, student_id FROM \"school.enrollment\"",
            "10|1|7",
            school,
            Rows,
            Declared
        );
    }

    // The SQL of the 'declare' leaves the keys that it finds in the comment of the table. They are those of the schema,
    // whose names a person knows, whatever the reference is between the two sides.
    [Test]
    [Arguments(Beside)]
    [Arguments(InTheKey)]
    public async Task PostgreSql_has_the_keys_of_the_schema_when_a_declare_makes_the_second_side(
        string school
    )
    {
        const string Declared = """
            module school
            alter entity Student { alter tenant: Region }
            declare { alter entity Enrollment { alter tenant: Region } } run {
              postgres::sql {
                DO $$
                BEGIN
                  EXECUTE format('COMMENT ON TABLE school.enrollment IS %L', (
                    SELECT string_agg(conname, ' ' ORDER BY conname)
                    FROM pg_constraint
                    WHERE conrelid = 'school.enrollment'::regclass AND contype = 'f'));
                END $$;
                ALTER TABLE school.enrollment
                  DROP CONSTRAINT enrollment_tenant_id_fkey,
                  ADD CONSTRAINT enrollment_tenant_id_fkey
                    FOREIGN KEY (tenant_id) REFERENCES school.region (id);
              }
            }
            """;

        await AppliesOnPostgreSqlAsync(
            "SELECT obj_description('school.enrollment'::regclass)",
            "enrollment_tenant_id_fkey enrollment_tenant_id_student_id_fkey",
            school,
            Rows,
            Declared
        );
    }

    // The keys over a column that takes another type go before the SQL of a person, and none comes in their place.
    [Test]
    [Arguments(Beside)]
    [Arguments(InTheKey)]
    public async Task PostgreSql_leaves_no_other_key_when_the_shared_part_takes_another_type(
        string school
    )
    {
        const string Declared = """
            module school
            alter entity Student { alter tenant: Region }
            declare { alter entity Enrollment { alter tenant: Region } } run {
              postgres::sql {
                ALTER TABLE school.enrollment DROP CONSTRAINT enrollment_tenant_id_fkey;
                ALTER TABLE school.enrollment ALTER COLUMN tenant_id TYPE bigint;
                ALTER TABLE school.enrollment
                  ADD CONSTRAINT enrollment_tenant_id_fkey
                    FOREIGN KEY (tenant_id) REFERENCES school.region (id),
                  ADD CONSTRAINT enrollment_tenant_id_student_id_fkey
                    FOREIGN KEY (tenant_id, student_id) REFERENCES school.student (tenant_id, id);
              }
            }
            """;

        await AppliesOnPostgreSqlAsync(
            "SELECT id, tenant_id, student_id FROM school.enrollment",
            "10|1|7",
            school.Replace("Region { id: Int", "Region { id: Long", StringComparison.Ordinal),
            Rows,
            Declared
        );
    }

    // The database cannot take away the 'unique' that a key refers to while it has that key.
    [Test]
    public async Task The_unique_of_the_target_goes_and_comes_back_between_the_two_sides()
    {
        const string Unique = """
            module school
            alter entity Student { alter tenant: Region }
            alter entity Student { remove unique(tenant, id) }
            sql { SELECT 1 }
            alter entity Student { add unique(tenant, id) }
            alter entity Enrollment { alter tenant: Region }
            """;

        await AppliesOnPostgreSqlAsync(
            "SELECT id, tenant_id, student_id FROM school.enrollment",
            "10|1|7",
            Beside,
            Rows,
            Unique
        );

        await AppliesOnSqliteAsync(
            "SELECT id, tenant_id, student_id FROM \"school.enrollment\"",
            "10|1|7",
            Beside,
            Rows,
            Unique
        );
    }

    [Test]
    [Arguments(Beside, "Long @primary")]
    [Arguments(InTheKey, "Long")]
    public async Task The_key_of_the_target_widens_between_the_two_sides(string school, string id)
    {
        var widened = $$"""
            module school
            alter entity Student { alter tenant: Region }
            alter entity Student { alter id: {{id}} }
            alter entity Enrollment { alter tenant: Region }
            """;

        await AppliesOnPostgreSqlAsync(
            "SELECT id, tenant_id, student_id FROM school.enrollment",
            "10|1|7",
            school,
            Rows,
            widened
        );

        await AppliesOnSqliteAsync(
            "SELECT id, tenant_id, student_id FROM \"school.enrollment\"",
            "10|1|7",
            school,
            Rows,
            widened
        );
    }

    // The reference is the same one under another name of itself, of its target or of a part of the key.
    [Test]
    [MatrixDataSource]
    public async Task A_rename_between_the_two_sides_leaves_the_reference_as_it_is(
        [Matrix(Beside, InTheKey)] string school,
        [Matrix("", "sql { SELECT 1 }")] string sql,
        [Matrix(
            "alter entity Enrollment { rename student to pupil }",
            "alter entity Enrollment { rename tenant to area }",
            "alter entity Student { rename tenant to area }",
            "alter entity Student { rename id to number }",
            "alter entity Student { rename id to number; rename tenant to id }",
            "alter entity Region { rename id to number }",
            "alter entity Tenant { rename id to number }",
            "rename entity Student to Pupil",
            "rename entity Enrollment to Registration",
            "rename module school to college"
        )]
            string rename
    )
    {
        var owner = rename.EndsWith("Registration", StringComparison.Ordinal)
            ? "Registration"
            : "Enrollment";

        var shared = rename.Contains("Enrollment { rename tenant", StringComparison.Ordinal)
            ? "area"
            : "tenant";

        var schema = rename.EndsWith("college", StringComparison.Ordinal) ? "college" : "school";
        var table = owner.ToLowerInvariant();

        var change = $$"""
            module school
            alter entity Student { alter tenant: Region }
            {{sql}}
            {{rename}}
            {{sql}}
            alter entity {{schema}}.{{owner}} { alter {{shared}}: {{schema}}.Region }
            """;

        await AppliesOnPostgreSqlAsync(
            $"SELECT * FROM {schema}.{table}",
            "10|1|7",
            school,
            Rows,
            change
        );

        await AppliesOnSqliteAsync(
            $"SELECT * FROM \"{schema}.{table}\"",
            "10|1|7",
            school,
            Rows,
            change
        );
    }

    [Test]
    public async Task PostgreSql_makes_a_reference_by_a_part_that_is_added_later()
    {
        await AppliesOnPostgreSqlAsync("SELECT count(*) FROM app.booking", "0", Rooms + Booking);

        await AppliesOnPostgreSqlAsync(
            "SELECT count(*) FROM app.booking",
            "0",
            Rooms,
            "module app\n" + Booking
        );
    }

    [Test]
    public async Task Sqlite_makes_a_reference_by_a_part_that_is_added_later()
    {
        await AppliesOnSqliteAsync("SELECT count(*) FROM \"app.booking\"", "0", Rooms + Booking);

        await AppliesOnSqliteAsync(
            "SELECT count(*) FROM \"app.booking\"",
            "0",
            Rooms,
            "module app\n" + Booking
        );
    }

    private static async Task AppliesOnPostgreSqlAsync(
        string query,
        string row,
        params string[] texts
    )
    {
        var directory = Directory(texts);
        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);

        await Assert.That(report.Refusal?.Message).IsNull();

        var final = directory.InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, database.ConnectionString))
            .IsEqualTo(string.Empty);

        await Assert.That(await database.RowsAsync(query)).IsEquivalentTo([row]);
    }

    private static async Task AppliesOnSqliteAsync(string query, string row, params string[] texts)
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(texts);

        await Assert.That(await database.DifferenceAsync(texts)).IsEmpty();
        await Assert.That(await database.RowsAsync(query)).IsEquivalentTo([row]);
    }
}
