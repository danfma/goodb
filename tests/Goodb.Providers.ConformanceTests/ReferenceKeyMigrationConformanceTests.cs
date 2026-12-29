using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.Migrations.Files;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 086 (Part 1): end-to-end migrations (<c>create</c>, <c>apply</c>, <c>status</c>, <c>ORM598</c>) on live
/// PostgreSQL and SQLite for <c>by (…)</c> unique-target references, all-shared references (add, alter rule, drop,
/// and PostgreSQL 15+ mixed required+optional <c>ON DELETE SET NULL ("col")</c>), and <c>@when_deleted(restrict)</c>.
/// </summary>
public sealed class ReferenceKeyMigrationConformanceTests
{
    private const string InitialSchema = """
        create module app;
        create entity Room {
          id: Int @primary;
          tenant_id: Int;
          code: String;
          rules { unique(tenant_id, code); }
        }
        create entity Booking {
          id: Int @primary;
          tenant_id: Int;
          room: Room by (tenant_id shared, code) @when_deleted(restrict);
        }
        create entity Parent {
          tenant_id: Int;
          id: Int;
          rules { primary(tenant_id, id); }
        }
        create entity Child {
          parent_id: Int @primary;
          tenant_id: Int;
          parent: Parent by (tenant_id shared, id shared with parent_id) @when_deleted(delete);
        }
        """;

    [Test]
    public async Task By_unique_restrict_and_all_shared_apply_and_report_UpToDate_on_both_databases()
    {
        // PostgreSQL
        await using var pg = await AppliedDatabase.CreateAsync();
        var pgApplier = new MigrationApplier(pg.DataSource, AppliedDatabase.ToolVersion);

        var pgReport = await pgApplier.ApplyAsync(PgDirectory(InitialSchema));
        await Assert.That(pgReport.Refusal).IsNull();

        await pg.ExecuteAsync(
            """
            INSERT INTO app.room (id, tenant_id, code) VALUES (1, 1, 'A1'), (2, 2, 'B2');
            INSERT INTO app.booking (id, tenant_id, room_code) VALUES (10, 1, 'A1');
            INSERT INTO app.parent (tenant_id, id) VALUES (1, 100), (2, 200);
            INSERT INTO app.child (parent_id, tenant_id) VALUES (100, 1), (200, 2);
            """
        );

        // Cross-tenant booking refused; deleting referenced room refused by RESTRICT; deleting parent cascades child.
        await Assert
            .That(async () =>
                await pg.ExecuteAsync(
                    "INSERT INTO app.booking (id, tenant_id, room_code) VALUES (11, 1, 'B2')"
                )
            )
            .ThrowsException();

        await Assert
            .That(async () => await pg.ExecuteAsync("DELETE FROM app.room WHERE id = 1"))
            .ThrowsException();

        await pg.ExecuteAsync("DELETE FROM app.parent WHERE tenant_id = 1 AND id = 100");

        await Assert
            .That(await pg.RowsAsync("SELECT parent_id, tenant_id FROM app.child"))
            .IsEquivalentTo(["200|2"]);

        var pgStatus = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            InitialSchema
        );

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(pgStatus.Divergences).IsEmpty();

        // SQLite
        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(InitialSchema);

        await sq.ExecuteAsync(
            """
            INSERT INTO "app.room" (id, tenant_id, code) VALUES (1, 1, 'A1'), (2, 2, 'B2');
            INSERT INTO "app.booking" (id, tenant_id, room_code) VALUES (10, 1, 'A1');
            INSERT INTO "app.parent" (tenant_id, id) VALUES (1, 100), (2, 200);
            INSERT INTO "app.child" (parent_id, tenant_id) VALUES (100, 1), (200, 2);
            """
        );

        await Assert
            .That(async () =>
                await sq.ExecuteAsync(
                    "PRAGMA foreign_keys = ON; INSERT INTO \"app.booking\" (id, tenant_id, room_code) VALUES (11, 1, 'B2')"
                )
            )
            .ThrowsException();

        await Assert
            .That(async () =>
                await sq.ExecuteAsync(
                    "PRAGMA foreign_keys = ON; DELETE FROM \"app.room\" WHERE id = 1"
                )
            )
            .ThrowsException();

        await sq.ExecuteAsync(
            "PRAGMA foreign_keys = ON; DELETE FROM \"app.parent\" WHERE tenant_id = 1 AND id = 100"
        );

        await Assert
            .That(await sq.RowsAsync("SELECT parent_id, tenant_id FROM \"app.child\""))
            .IsEquivalentTo(["200|2"]);

        var sqStatus = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            InitialSchema
        );

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(sqStatus.Divergences).IsEmpty();
    }

    [Test]
    public async Task All_shared_reference_can_be_added_altered_and_dropped_by_create_on_both_databases()
    {
        const string step1 = """
            entity Room { id: Int @primary; code: String @unique; }
            entity Stay { id: Int @primary; room_code: String; }
            """;

        const string step2 = """
            entity Room { id: Int @primary; code: String @unique; }
            entity Stay { id: Int @primary; room_code: String; room: Room by (code shared with room_code); }
            """;

        const string step3 = """
            entity Room { id: Int @primary; code: String @unique; }
            entity Stay { id: Int @primary; room_code: String; room: Room by (code shared with room_code) @when_deleted(restrict); }
            """;

        var migrations = Authored(step1, step2, step3, step1);

        await Assert
            .That(migrations[1])
            .Contains("add room: Room by (code shared with room_code);");

        await Assert
            .That(migrations[2])
            .Contains("alter room: Room by (code shared with room_code) @when_deleted(restrict);");

        await Assert.That(migrations[3]).Contains("drop room;");

        // Apply all 4 steps on PostgreSQL and verify data preserved.
        await using var pg = await AppliedDatabase.CreateAsync();
        var pgApplier = new MigrationApplier(pg.DataSource, AppliedDatabase.ToolVersion);

        await Assert
            .That((await pgApplier.ApplyAsync(PgDirectory(migrations[0]))).Refusal)
            .IsNull();

        await pg.ExecuteAsync(
            "INSERT INTO app.room (id, code) VALUES (1, 'A1'); INSERT INTO app.stay (id, room_code) VALUES (10, 'A1');"
        );

        await Assert
            .That(
                (
                    await pgApplier.ApplyAsync(
                        PgDirectory(migrations[0], migrations[1], migrations[2])
                    )
                ).Refusal
            )
            .IsNull();

        await Assert
            .That(async () => await pg.ExecuteAsync("DELETE FROM app.room WHERE id = 1"))
            .ThrowsException();

        await Assert
            .That(
                (
                    await pgApplier.ApplyAsync(PgDirectory(migrations), allowDestructive: true)
                ).Refusal
            )
            .IsNull();

        // After dropping the all-shared reference, room_code column and data remain, and Room 1 can now be deleted.
        await pg.ExecuteAsync("DELETE FROM app.room WHERE id = 1");

        await Assert
            .That(await pg.RowsAsync("SELECT id, room_code FROM app.stay"))
            .IsEquivalentTo(["10|A1"]);

        // Apply all 4 steps on SQLite and verify data preserved.
        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(migrations[0]);

        await sq.ExecuteAsync(
            "INSERT INTO \"app.room\" (id, code) VALUES (1, 'A1'); INSERT INTO \"app.stay\" (id, room_code) VALUES (10, 'A1');"
        );

        await sq.AppliesAsync(migrations[0], migrations[1], migrations[2]);

        await Assert
            .That(async () =>
                await sq.ExecuteAsync(
                    "PRAGMA foreign_keys = ON; DELETE FROM \"app.room\" WHERE id = 1"
                )
            )
            .ThrowsException();

        await sq.AppliesAsync(migrations);
        await sq.ExecuteAsync("PRAGMA foreign_keys = ON; DELETE FROM \"app.room\" WHERE id = 1");

        await Assert
            .That(await sq.RowsAsync("SELECT id, room_code FROM \"app.stay\""))
            .IsEquivalentTo(["10|A1"]);
    }

    [Test]
    public async Task Mixed_required_and_optional_all_shared_set_null_clears_only_optional_column_on_PostgreSql()
    {
        const string pgSchema = """
            create module app;
            create entity Room {
              id: Int @primary;
              tenant_id: Int;
              code: String;
              rules { unique(tenant_id, code); }
            }
            create entity Stay {
              id: Int @primary;
              tenant_id: Int;
              room_code: String?;
              room: Room? by (tenant_id shared, code shared with room_code) @when_deleted(null);
            }
            """;

        await using var pg = await AppliedDatabase.CreateAsync();
        var pgApplier = new MigrationApplier(pg.DataSource, AppliedDatabase.ToolVersion);

        var applied = await pgApplier.ApplyAsync(
            PgDirectory([pgSchema], TargetDatabase.PostgreSql)
        );

        await Assert.That(applied.Refusal).IsNull();

        await pg.ExecuteAsync(
            """
            INSERT INTO app.room (id, tenant_id, code) VALUES (1, 7, 'A1');
            INSERT INTO app.stay (id, tenant_id, room_code) VALUES (10, 7, 'A1');
            """
        );

        // Deleting Room 1 clears ONLY room_code while keeping required tenant_id = 7 intact!
        await pg.ExecuteAsync("DELETE FROM app.room WHERE id = 1");

        await Assert
            .That(
                await pg.RowsAsync(
                    "SELECT id || ':' || tenant_id || ':' || coalesce(room_code, '-') FROM app.stay"
                )
            )
            .IsEquivalentTo(["10:7:-"]);

        var status = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            TargetDatabase.PostgreSql,
            pgSchema
        );

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences).IsEmpty();
    }

    [Test]
    public async Task Status_reports_ORM598_when_database_lacks_restrict_rule_on_PostgreSql_and_Sqlite()
    {
        const string migration = """
            create module app;
            create entity Room { id: Int @primary; code: String @unique; }
            create entity Booking { id: Int @primary; room: Room by (code) @when_deleted(restrict); }
            """;

        // PostgreSQL: replace RESTRICT with NO ACTION in live DB -> status reports ORM598 Diverged.
        await using var pg = await AppliedDatabase.CreateAsync();
        var pgApplier = new MigrationApplier(pg.DataSource, AppliedDatabase.ToolVersion);

        await Assert.That((await pgApplier.ApplyAsync(PgDirectory(migration))).Refusal).IsNull();

        await pg.ExecuteAsync(
            """
            ALTER TABLE app.booking DROP CONSTRAINT booking_room_code_fkey;
            ALTER TABLE app.booking ADD CONSTRAINT booking_room_code_fkey
              FOREIGN KEY (room_code) REFERENCES app.room (code);
            """
        );

        var pgStatus = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            migration
        );

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(pgStatus.Divergences.Select(x => x.Code)).Contains("ORM598");

        // SQLite: rebuild table without ON DELETE RESTRICT -> status reports ORM598 Diverged.
        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(migration);

        await sq.ExecuteAsync(
            """
            PRAGMA foreign_keys = OFF;
            CREATE TABLE "app.booking_new" ("id" INTEGER NOT NULL PRIMARY KEY, "room_code" TEXT NOT NULL, FOREIGN KEY ("room_code") REFERENCES "app.room" ("code"));
            DROP TABLE "app.booking";
            ALTER TABLE "app.booking_new" RENAME TO "app.booking";
            PRAGMA foreign_keys = ON;
            """
        );

        var sqStatus = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            migration
        );

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(sqStatus.Divergences.Select(x => x.Code)).Contains("ORM598");
    }

    [Test]
    public async Task Keyless_target_referenced_by_unique_applies_and_reports_UpToDate_on_both_databases()
    {
        const string migration = """
            create module app;
            create entity Room {
              tenant_id: Int;
              code: String;
              rules { unique(tenant_id, code); }
            }
            create entity Booking {
              id: Int @primary;
              tenant_id: Int;
              room: Room by (tenant_id shared, code);
            }
            """;

        // PostgreSQL
        await using var pg = await AppliedDatabase.CreateAsync();
        var pgApplier = new MigrationApplier(pg.DataSource, AppliedDatabase.ToolVersion);

        await Assert.That((await pgApplier.ApplyAsync(PgDirectory(migration))).Refusal).IsNull();

        await pg.ExecuteAsync(
            """
            INSERT INTO app.room (tenant_id, code) VALUES (1, 'A1'), (2, 'B2');
            INSERT INTO app.booking (id, tenant_id, room_code) VALUES (10, 1, 'A1');
            """
        );

        await Assert
            .That(async () =>
                await pg.ExecuteAsync(
                    "INSERT INTO app.booking (id, tenant_id, room_code) VALUES (11, 1, 'B2')"
                )
            )
            .ThrowsException();

        var pgStatus = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            migration
        );

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(pgStatus.Divergences).IsEmpty();

        // SQLite
        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(migration);

        await sq.ExecuteAsync(
            """
            INSERT INTO "app.room" (tenant_id, code) VALUES (1, 'A1'), (2, 'B2');
            INSERT INTO "app.booking" (id, tenant_id, room_code) VALUES (10, 1, 'A1');
            """
        );

        await Assert
            .That(async () =>
                await sq.ExecuteAsync(
                    "PRAGMA foreign_keys = ON; INSERT INTO \"app.booking\" (id, tenant_id, room_code) VALUES (11, 1, 'B2')"
                )
            )
            .ThrowsException();

        var sqStatus = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            migration
        );

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(sqStatus.Divergences).IsEmpty();
    }

    [Test]
    public async Task Status_reports_ORM598_when_referenced_key_differs_without_when_deleted_on_PostgreSql_and_Sqlite()
    {
        const string migration = """
            create module app;
            create entity Room {
              id: Int @primary;
              code: String @unique;
              alt_code: String @unique;
            }
            create entity Booking {
              id: Int @primary;
              room: Room by (code);
            }
            """;

        // PostgreSQL: live FK points to alt_code instead of code, with no @when_deleted declared.
        await using var pg = await AppliedDatabase.CreateAsync();
        var pgApplier = new MigrationApplier(pg.DataSource, AppliedDatabase.ToolVersion);

        await Assert.That((await pgApplier.ApplyAsync(PgDirectory(migration))).Refusal).IsNull();

        await pg.ExecuteAsync(
            """
            ALTER TABLE app.booking DROP CONSTRAINT booking_room_code_fkey;
            ALTER TABLE app.booking ADD CONSTRAINT booking_room_code_fkey
              FOREIGN KEY (room_code) REFERENCES app.room (alt_code);
            """
        );

        var pgStatus = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            migration
        );

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(pgStatus.Divergences.Select(x => x.Code)).Contains("ORM598");

        var pgMessage = string.Join('\n', pgStatus.Divergences.Select(x => x.Message));

        const string fixPg =
            "ALTER TABLE \"app\".\"booking\" DROP CONSTRAINT \"booking_room_code_fkey\", "
            + "ADD CONSTRAINT \"booking_room_code_fkey\" "
            + "FOREIGN KEY (\"room_code\") REFERENCES \"app\".\"room\" (\"code\");";

        await Assert.That(pgMessage).Contains("alt_code").And.Contains(fixPg);

        await pg.ExecuteAsync(fixPg);

        var pgResolved = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            migration
        );

        await Assert.That(pgResolved.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(pgResolved.Divergences).IsEmpty();

        // SQLite: rebuild table with FK pointing to alt_code instead of code.
        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(migration);

        await sq.ExecuteAsync(
            """
            PRAGMA foreign_keys = OFF;
            CREATE TABLE "app.booking_new" (
              "id" INTEGER NOT NULL PRIMARY KEY,
              "room_code" TEXT NOT NULL,
              FOREIGN KEY ("room_code") REFERENCES "app.room" ("alt_code")
            );
            DROP TABLE "app.booking";
            ALTER TABLE "app.booking_new" RENAME TO "app.booking";
            PRAGMA foreign_keys = ON;
            """
        );

        var sqStatus = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            migration
        );

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(sqStatus.Divergences.Select(x => x.Code)).Contains("ORM598");

        await Assert
            .That(string.Join('\n', sqStatus.Divergences.Select(x => x.Message)))
            .Contains("alt_code")
            .And.Contains("REFERENCES \"app.room\" (\"code\")");
    }

    [Test]
    public async Task Status_reports_ORM598_when_database_fk_has_more_local_columns_than_declared_on_PostgreSql_and_Sqlite()
    {
        const string schema = """
            create module app;
            create entity Student {
              id: Int @primary;
              tenant_id: Int;
              rules { unique(tenant_id, id); }
            }
            create entity Enrollment {
              id: Int @primary;
              tenant_id: Int;
              student: Student;
            }
            """;

        // PostgreSQL: DB has composite FK (tenant_id, student_id) while schema declares plain student: Student.
        await using var pg = await AppliedDatabase.CreateAsync();

        await pg.ExecuteAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.student (id integer PRIMARY KEY, tenant_id integer NOT NULL, UNIQUE (tenant_id, id));
            CREATE TABLE app.enrollment (
              id integer PRIMARY KEY,
              tenant_id integer NOT NULL,
              student_id integer NOT NULL,
              CONSTRAINT enrollment_tenant_id_student_id_fkey
                FOREIGN KEY (tenant_id, student_id) REFERENCES app.student (tenant_id, id)
            );
            """
        );

        var pgBaseline = await new MigrationRecorder(
            PgDirectory(schema),
            pg.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(pgBaseline.Refusal).IsNull();

        var pgStatus = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            schema
        );

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(pgStatus.Divergences.Select(x => x.Code)).Contains("ORM598");

        // SQLite: DB has composite FK (tenant_id, student_id) while schema declares plain student: Student.
        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.student" (
              "id" INTEGER NOT NULL PRIMARY KEY,
              "tenant_id" INTEGER NOT NULL,
              UNIQUE ("tenant_id", "id")
            );
            CREATE TABLE "app.enrollment" (
              "id" INTEGER NOT NULL PRIMARY KEY,
              "tenant_id" INTEGER NOT NULL,
              "student_id" INTEGER NOT NULL,
              FOREIGN KEY ("tenant_id", "student_id") REFERENCES "app.student" ("tenant_id", "id")
            );
            """
        );

        var sqBaseline = await new MigrationRecorder(
            LanguageMigrations.SqliteDirectory(schema),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(sqBaseline.Refusal).IsNull();

        var sqStatus = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            schema
        );

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(sqStatus.Divergences.Select(x => x.Code)).Contains("ORM598");
    }

    [Test]
    public async Task Dropping_all_shared_reference_over_adopted_Sqlite_cascade_fk_does_not_silently_leave_fk_active()
    {
        const string initial = """
            create module app;
            create entity Room { id: Int @primary; code: String @unique; }
            create entity Booking {
              id: Int @primary;
              room_code: String;
              room: Room by (code shared with room_code);
            }
            """;

        const string dropRef = """
            module app;
            alter entity Booking {
              drop room;
            }
            """;

        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.room" ("id" INTEGER NOT NULL PRIMARY KEY, "code" TEXT NOT NULL UNIQUE);
            CREATE TABLE "app.booking" (
              "id" INTEGER NOT NULL PRIMARY KEY,
              "room_code" TEXT NOT NULL,
              CONSTRAINT "booking_room_code_fkey"
                FOREIGN KEY ("room_code") REFERENCES "app.room" ("code") ON DELETE CASCADE
            );
            INSERT INTO "app.room" VALUES (1, 'A1');
            INSERT INTO "app.booking" VALUES (10, 'A1');
            """
        );

        var baseline = await new MigrationRecorder(
            LanguageMigrations.SqliteDirectory(initial),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(baseline.Refusal).IsNull();

        var report = await sq.ApplyAsync(initial, dropRef);

        // Must never silently succeed while leaving the undeclared ON DELETE CASCADE active.
        if (report.Refusal is null)
        {
            await sq.ExecuteAsync(
                "PRAGMA foreign_keys = ON; DELETE FROM \"app.room\" WHERE id = 1;"
            );

            await Assert.That(await sq.DataAsync("app.booking")).IsEquivalentTo(["10|'A1'"]);
        }
        else
        {
            await Assert.That(report.Refusal.Code).IsEqualTo("ORM249");
        }
    }

    private static string[] Authored(params string[] schemas)
    {
        var migrations = new List<string>();

        foreach (var schema in schemas)
        {
            var state =
                migrations.Count == 0
                    ? SchemaState.Empty
                    : MigrationReplay
                        .Run(
                            [
                                .. migrations.Select(
                                    (text, i) =>
                                        MigrationParser.Parse($"migrations/{i + 1:D4}_m.goml", text)
                                ),
                            ],
                            NamingConvention.SnakeCase
                        )
                        .Final;

            var declared = DeclaredSchema.Read(
                [new SchemaSource("schema/app.goql", "module app;\n" + schema, "snake_case")],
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

    private static PreparedDirectory PgDirectory(params string[] texts) =>
        PgDirectory(texts, target: null);

    private static PreparedDirectory PgDirectory(
        IReadOnlyList<string> texts,
        TargetDatabase? target
    )
    {
        var reading = ReadableDirectory.From(LanguageMigrations.Files(texts), target: target);

        if (reading.Directory is null)
        {
            throw new InvalidOperationException(
                string.Join("\n", reading.Diagnostics.Select(x => x.Message))
            );
        }

        return PreparedDirectory.Of(reading.Directory, PostgreSqlMigrationDatabase.Instance);
    }

    private static Task<MigrationStatus> ReadStatusAsync(
        IMigrationDatabase database,
        IDataSource dataSource,
        params string[] texts
    ) => ReadStatusAsync(database, dataSource, target: null, texts);

    private static async Task<MigrationStatus> ReadStatusAsync(
        IMigrationDatabase database,
        IDataSource dataSource,
        TargetDatabase? target,
        params string[] texts
    )
    {
        var reading = ReadableDirectory.From(LanguageMigrations.Files(texts), target: target);

        var reader = new MigrationStatusReader(reading.Directory!, database)
        {
            Target = target ?? TargetDatabase.Every,
        };

        return await reader.ReadAsync(dataSource, project: null);
    }
}
