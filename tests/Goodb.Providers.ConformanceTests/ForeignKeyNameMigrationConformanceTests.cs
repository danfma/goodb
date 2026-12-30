using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// <c>@foreign_key(name: "…")</c> (091) on the databases themselves: a new one, and one that was there with a name of
/// its own, which <c>baseline</c> records and a later migration changes.
/// </summary>
public sealed class ForeignKeyNameMigrationConformanceTests
{
    private const string Named = """
        create module app
        create entity Student { id: Int @primary }
        create entity Booking {
          id: Int @primary
          student: Student @foreign_key(name: "fk_booking_student")
        }
        """;

    private const string Unnamed = """
        create module app
        create entity Student { id: Int @primary }
        create entity Booking {
          id: Int @primary
          student: Student
        }
        """;

    private const string TwoToOneTable = """
        create module app
        create entity Student { id: Int @primary; serial: Int @unique }
        create entity Booking {
          id: Int @primary
          n: Int
          a: Student by (id shared with n) @foreign_key(name: "fk_a")
          b: Student by (serial shared with n) @foreign_key(name: "fk_b")
        }
        """;

    private const string ExistingOnPostgreSql = """
        CREATE SCHEMA app;
        CREATE TABLE app.student (id integer PRIMARY KEY);
        CREATE TABLE app.booking (
          id integer PRIMARY KEY,
          student_id integer NOT NULL,
          CONSTRAINT fk_booking_student FOREIGN KEY (student_id) REFERENCES app.student (id)
        );
        INSERT INTO app.student VALUES (1), (2);
        INSERT INTO app.booking VALUES (10, 1), (20, 2);
        """;

    private const string ExistingOnSqlite = """
        CREATE TABLE "app.student" ("id" INTEGER NOT NULL PRIMARY KEY);
        CREATE TABLE "app.booking" (
          "id" INTEGER NOT NULL PRIMARY KEY,
          "student_id" INTEGER NOT NULL,
          CONSTRAINT "fk_booking_student" FOREIGN KEY ("student_id") REFERENCES "app.student" ("id")
        );
        INSERT INTO "app.student" VALUES (1), (2);
        INSERT INTO "app.booking" VALUES (10, 1), (20, 2);
        """;

    [Test]
    public async Task An_existing_key_of_that_name_is_recorded_and_keeps_it_when_its_rule_changes_on_PostgreSql()
    {
        var cascade = Altered(
            "student: Student @foreign_key(name: \"fk_booking_student\") @when_deleted(delete)"
        );

        await using var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync(ExistingOnPostgreSql);

        await BaselineAsync(OnPostgreSql(Named), database.DataSource);

        var before = await StatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            Named
        );

        var applied = await ApplyAsync(OnPostgreSql(Named, cascade), database.DataSource);

        var after = await StatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            Named,
            cascade
        );

        await Assert.That(before).IsEqualTo("UpToDate");
        await Assert.That(applied.Refusal).IsNull();
        await Assert.That(after).IsEqualTo("UpToDate");

        await Assert
            .That(await KeysAsync(database))
            .IsEquivalentTo([
                "fk_booking_student: FOREIGN KEY (student_id) REFERENCES app.student(id) ON DELETE CASCADE",
            ]);

        await database.ExecuteAsync("DELETE FROM app.student WHERE id = 1");

        await Assert
            .That(await database.RowsAsync("SELECT id::text FROM app.booking"))
            .IsEquivalentTo(["20"]);
    }

    [Test]
    public async Task An_existing_key_of_that_name_is_recorded_and_keeps_it_when_its_rule_changes_on_Sqlite()
    {
        var cascade = Altered(
            "student: Student @foreign_key(name: \"fk_booking_student\") @when_deleted(delete)"
        );

        await using var database = SqliteAppliedDatabase.Create();
        await database.ExecuteAsync(ExistingOnSqlite);

        await BaselineAsync(OnSqlite(Named), database.DataSource);

        var before = await StatusAsync(
            SqliteMigrationDatabase.Instance,
            database.DataSource,
            Named
        );

        var applied = await ApplyAsync(OnSqlite(Named, cascade), database.DataSource);

        var after = await StatusAsync(
            SqliteMigrationDatabase.Instance,
            database.DataSource,
            Named,
            cascade
        );

        await Assert.That(before).IsEqualTo("UpToDate");
        await Assert.That(applied.Refusal).IsNull();
        await Assert.That(after).IsEqualTo("UpToDate");

        await Assert
            .That(await database.TableSqlAsync("app.booking"))
            .Contains(
                "CONSTRAINT \"fk_booking_student\" FOREIGN KEY (\"student_id\") REFERENCES \"app.student\" (\"id\") ON DELETE CASCADE"
            );

        await database.ExecuteAsync("DELETE FROM \"app.student\" WHERE id = 1");

        await Assert
            .That(await database.RowsAsync("SELECT id FROM \"app.booking\""))
            .IsEquivalentTo(["20"]);
    }

    // The key is found by its columns and its target, so this never failed; what it lost was the name.
    [Test]
    public async Task Without_the_annotation_the_change_of_the_rule_gives_the_key_the_derived_name()
    {
        var cascade = Altered("student: Student @when_deleted(delete)");
        await using var postgres = await AppliedDatabase.CreateAsync();
        await postgres.ExecuteAsync(ExistingOnPostgreSql);
        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.ExecuteAsync(ExistingOnSqlite);

        await BaselineAsync(OnPostgreSql(Unnamed), postgres.DataSource);
        await BaselineAsync(OnSqlite(Unnamed), sqlite.DataSource);
        var onPostgres = await ApplyAsync(OnPostgreSql(Unnamed, cascade), postgres.DataSource);
        var onSqlite = await ApplyAsync(OnSqlite(Unnamed, cascade), sqlite.DataSource);

        await Assert.That(onPostgres.Refusal).IsNull();
        await Assert.That(onSqlite.Refusal).IsNull();

        await Assert
            .That(await KeysAsync(postgres))
            .IsEquivalentTo([
                "booking_student_id_fkey: FOREIGN KEY (student_id) REFERENCES app.student(id) ON DELETE CASCADE",
            ]);

        await Assert
            .That(await sqlite.TableSqlAsync("app.booking"))
            .Contains("CONSTRAINT \"booking_student_id_fkey\"")
            .And.DoesNotContain("fk_booking_student");
    }

    [Test]
    public async Task A_name_that_is_given_changed_and_removed_renames_the_key_on_PostgreSql()
    {
        var given = Altered("student: Student @foreign_key(name: \"fk_booking_student\")");
        var changed = Altered("student: Student @foreign_key(name: \"FK Booking\")");
        var removed = Altered("student: Student");
        await using var database = await AppliedDatabase.CreateAsync();
        var names = new List<string>();

        var steps = new string[][]
        {
            [Unnamed],
            [Unnamed, given],
            [Unnamed, given, changed],
            [Unnamed, given, changed, removed],
        };

        foreach (var texts in steps)
        {
            var report = await ApplyAsync(OnPostgreSql(texts), database.DataSource);

            await Assert.That(report.Refusal).IsNull();
            names.AddRange((await KeysAsync(database)).Select(x => x.Split(':')[0]));
        }

        await Assert
            .That(names)
            .IsEquivalentTo([
                "booking_student_id_fkey",
                "fk_booking_student",
                "FK Booking",
                "booking_student_id_fkey",
            ]);
    }

    // A database that was taken over has the name already, and the migration that says it has nothing to do.
    [Test]
    public async Task Giving_the_name_that_the_key_has_already_is_accepted_on_both_databases()
    {
        var given = Altered("student: Student @foreign_key(name: \"fk_booking_student\")");
        await using var postgres = await AppliedDatabase.CreateAsync();
        await postgres.ExecuteAsync(ExistingOnPostgreSql);
        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.ExecuteAsync(ExistingOnSqlite);

        await BaselineAsync(OnPostgreSql(Unnamed), postgres.DataSource);
        await BaselineAsync(OnSqlite(Unnamed), sqlite.DataSource);
        var onPostgres = await ApplyAsync(OnPostgreSql(Unnamed, given), postgres.DataSource);
        var onSqlite = await ApplyAsync(OnSqlite(Unnamed, given), sqlite.DataSource);

        await Assert.That(onPostgres.Refusal).IsNull();
        await Assert.That(onSqlite.Refusal).IsNull();
        await Assert.That((await KeysAsync(postgres))[0]).StartsWith("fk_booking_student:");

        await Assert
            .That(await sqlite.TableSqlAsync("app.booking"))
            .Contains("CONSTRAINT \"fk_booking_student\"");
    }

    // SQLite renames no constraint and drops no foreign key by its name: a table is not written again for it alone.
    [Test]
    public async Task A_name_alone_changes_nothing_on_Sqlite_until_the_table_is_written_again()
    {
        var given = Altered("student: Student @foreign_key(name: \"fk_booking_student\")");

        var cascade = Altered(
            "student: Student @foreign_key(name: \"fk_booking_student\") @when_deleted(delete)"
        );

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Unnamed);

        await database.AppliesAsync(Unnamed, given);
        var alone = await database.TableSqlAsync("app.booking");

        var status = await StatusAsync(
            SqliteMigrationDatabase.Instance,
            database.DataSource,
            Unnamed,
            given
        );

        await database.AppliesAsync(Unnamed, given, cascade);
        var written = await database.TableSqlAsync("app.booking");

        await Assert.That(alone).Contains("booking_student_id_fkey");
        await Assert.That(status).IsEqualTo("UpToDate");
        await Assert.That(written).Contains("CONSTRAINT \"fk_booking_student\"");
    }

    [Test]
    public async Task Status_gives_a_key_that_is_missing_the_name_that_is_written()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await ApplyAsync(OnPostgreSql(Named), postgres.DataSource);
        await postgres.ExecuteAsync("ALTER TABLE app.booking DROP CONSTRAINT fk_booking_student");
        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(Named);

        await sqlite.RewriteAsync(
            "app.booking",
            sql =>
                sql[..sql.IndexOf(", CONSTRAINT \"fk_booking_student\"", StringComparison.Ordinal)]
                + ")"
        );

        var onPostgres = await StatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            postgres.DataSource,
            Named
        );

        var onSqlite = await StatusAsync(
            SqliteMigrationDatabase.Instance,
            sqlite.DataSource,
            Named
        );

        await Assert
            .That(onPostgres)
            .Contains("ADD CONSTRAINT \"fk_booking_student\" FOREIGN KEY (\"student_id\")");

        await Assert.That(onSqlite).Contains("(declared as \"fk_booking_student\")");
    }

    // 'baseline' finds a key by its columns, so a name that is of another key is recorded, with a remark.
    [Test]
    [Arguments("student: Student @foreign_key(name: \"fk_tutor\") @when_deleted(delete)", false)]
    [Arguments("student: Student @foreign_key(name: \"fk_pupil\")", true)]
    public async Task A_name_that_is_of_another_key_never_reaches_that_key_on_PostgreSql(
        string member,
        bool isApplied
    )
    {
        const string misnamed = """
            create module app
            create entity Student { id: Int @primary }
            create entity Booking {
              id: Int @primary
              student: Student @foreign_key(name: "fk_tutor")
              tutor: Student @foreign_key(name: "fk_of_tutor")
            }
            """;

        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            """
            CREATE SCHEMA app;

            CREATE TABLE app.student (id integer PRIMARY KEY);
            CREATE TABLE app.booking (
              id integer PRIMARY KEY,
              student_id integer NOT NULL CONSTRAINT fk_student REFERENCES app.student (id),
              tutor_id integer NOT NULL CONSTRAINT fk_tutor REFERENCES app.student (id)
            );
            """
        );

        var baseline = await new MigrationRecorder(
            OnPostgreSql(misnamed),
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(baseline.Refusal).IsNull();

        await Assert
            .That(string.Join('\n', baseline.Notes))
            .Contains(
                "is named \"fk_tutor\" in the schema, which is the name of another foreign key of the table"
            )
            .And.Contains(
                "Run: ALTER TABLE \"app\".\"booking\" RENAME CONSTRAINT \"fk_tutor\" TO \"fk_of_tutor\";"
            );

        var report = await ApplyAsync(OnPostgreSql(misnamed, Altered(member)), database.DataSource);

        await Assert.That(report.Refusal is null).IsEqualTo(isApplied);

        await Assert
            .That(await KeysAsync(database))
            .IsEquivalentTo([
                $"{(isApplied ? "fk_pupil" : "fk_student")}: FOREIGN KEY (student_id) REFERENCES app.student(id)",
                "fk_tutor: FOREIGN KEY (tutor_id) REFERENCES app.student(id)",
            ]);
    }

    [Test]
    public async Task A_rename_fails_where_no_key_is_over_the_columns_and_another_one_has_the_name()
    {
        const string misnamed = """
            create module app
            create entity Student { id: Int @primary }
            create entity Booking {
              id: Int @primary
              student: Student @foreign_key(name: "fk_tutor")
              tutor: Student @foreign_key(name: "fk_of_tutor")
            }
            """;

        var renamed = Altered("student: Student @foreign_key(name: \"fk_pupil\")");
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(OnPostgreSql(misnamed), database.DataSource);

        await database.ExecuteAsync(
            """
            ALTER TABLE app.booking DROP CONSTRAINT fk_tutor;
            ALTER TABLE app.booking RENAME CONSTRAINT fk_of_tutor TO fk_tutor;
            """
        );

        var report = await ApplyAsync(OnPostgreSql(misnamed, renamed), database.DataSource);

        await Assert.That(report.Refusal!.Message).Contains("has no foreign key \"fk_tutor\" over");

        await Assert
            .That(await KeysAsync(database))
            .IsEquivalentTo(["fk_tutor: FOREIGN KEY (tutor_id) REFERENCES app.student(id)"]);
    }

    // 'baseline' takes the columns of a key in any order, and so has what comes after it.
    [Test]
    [Arguments("@when_deleted(delete)", "booking_tenant_id_room_code_fkey", true)]
    [Arguments("@foreign_key(name: \"fk_room\")", "fk_room", false)]
    [Arguments("@column(\"room_no\")", "booking_tenant_id_room_no_fkey", false)]
    public async Task A_key_over_the_columns_in_another_order_is_found_on_PostgreSql(
        string annotation,
        string name,
        bool cascades
    )
    {
        const string schema = """
            create module app
            create entity Room { id: Int @primary; tenant_id: Int; code: String; rules { unique(tenant_id, code) } }
            create entity Booking {
              id: Int @primary
              tenant_id: Int
              room: Room by (tenant_id shared, code)
            }
            """;

        var changed = Altered($"room: Room by (tenant_id shared, code) {annotation}");
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.room (
              id integer PRIMARY KEY, tenant_id integer NOT NULL, code text NOT NULL,
              CONSTRAINT room_tenant_id_code_key UNIQUE (tenant_id, code)
            );
            CREATE TABLE app.booking (
              id integer PRIMARY KEY, tenant_id integer NOT NULL, room_code text NOT NULL,
              CONSTRAINT booking_tenant_id_room_code_fkey
                FOREIGN KEY (room_code, tenant_id) REFERENCES app.room (code, tenant_id)
            );
            """
        );

        await BaselineAsync(OnPostgreSql(schema), database.DataSource);
        var report = await ApplyAsync(OnPostgreSql(schema, changed), database.DataSource);
        var keys = await KeysAsync(database);

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(keys).Count().IsEqualTo(1);
        await Assert.That(keys[0]).StartsWith(name + ":");
        await Assert.That(keys[0].Contains("ON DELETE CASCADE")).IsEqualTo(cascades);
    }

    // Two references that share every part may be over the same columns, and only the target tells their keys apart.
    [Test]
    public async Task Of_two_keys_over_the_same_columns_the_target_says_which_on_PostgreSql()
    {
        const string schema = """
            create module app
            create entity Hall { id: Int @primary; code: String @unique }
            create entity Room { id: Int @primary; code: String @unique }
            create entity Booking {
              id: Int @primary
              place: String
              room: Room by (code shared with place) @foreign_key(name: "fk_hall")
              hall: Hall by (code shared with place) @foreign_key(name: "fk_of_hall")
            }
            """;

        var renamed = Altered(
            "room: Room by (code shared with place) @foreign_key(name: \"fk_room\")"
        );

        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(OnPostgreSql(schema), database.DataSource);

        await database.ExecuteAsync(
            """
            ALTER TABLE app.booking RENAME CONSTRAINT fk_hall TO legacy;
            ALTER TABLE app.booking RENAME CONSTRAINT fk_of_hall TO fk_hall;
            """
        );

        var report = await ApplyAsync(OnPostgreSql(schema, renamed), database.DataSource);

        await Assert.That(report.Refusal).IsNull();

        await Assert
            .That(await KeysAsync(database))
            .IsEquivalentTo([
                "fk_hall: FOREIGN KEY (place) REFERENCES app.hall(code)",
                "fk_room: FOREIGN KEY (place) REFERENCES app.room(code)",
            ]);
    }

    // The keys of 'a' and 'b' differ in the column that they refer to alone.
    [Test]
    [Arguments(
        "alter b: Student by (serial shared with n) @foreign_key(name: \"fk_b\") @when_deleted(delete)",
        true
    )]
    [Arguments("drop b", false)]
    public async Task A_key_to_another_column_of_the_same_table_stays_on_both_databases(
        string change,
        bool isStillThere
    )
    {
        var changed = $$"""
            module app
            alter entity Booking {
              {{change}}
            }
            """;

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(OnPostgreSql(TwoToOneTable), postgres.DataSource);
        await sqlite.AppliesAsync(TwoToOneTable);

        var report = await ApplyAsync(OnPostgreSql(TwoToOneTable, changed), postgres.DataSource);
        await sqlite.AppliesAsync(TwoToOneTable, changed);

        await Assert.That(report.Refusal).IsNull();

        var onPostgreSql = (await KeysAsync(postgres)).Order(StringComparer.Ordinal);

        var onSqlite = await sqlite.RowsAsync(
            "SELECT \"to\" || ' ' || on_delete FROM pragma_foreign_key_list('app.booking') ORDER BY 1"
        );

        await Assert
            .That(string.Join('\n', onPostgreSql))
            .IsEqualTo(
                "fk_a: FOREIGN KEY (n) REFERENCES app.student(id)"
                    + (
                        isStillThere
                            ? "\nfk_b: FOREIGN KEY (n) REFERENCES app.student(serial) ON DELETE CASCADE"
                            : ""
                    )
            );

        await Assert
            .That(string.Join(", ", onSqlite))
            .IsEqualTo("id NO ACTION" + (isStillThere ? ", serial CASCADE" : ""));
    }

    [Test]
    public async Task A_script_drops_the_key_to_that_column_alone_on_Sqlite()
    {
        const string dropped = """
            module app
            alter entity Booking {
              drop b
            }
            """;

        var script = MigrationScript
            .Write(
                OnSqlite(TwoToOneTable, dropped).Sequence,
                AppliedDatabase.ToolVersion,
                allowDestructive: true
            )
            .Script!;

        await using var database = SqliteAppliedDatabase.Create();

        await Assert.That(await database.RunScriptAsync(script)).IsEmpty();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT \"to\" FROM pragma_foreign_key_list('app.booking')"
                )
            )
            .IsEquivalentTo(["id"]);
    }

    private static string Altered(string member) =>
        $$"""
            module app
            alter entity Booking { alter {{member}} }
            """;

    private static Task<List<string>> KeysAsync(AppliedDatabase database) =>
        database.RowsAsync(
            "SELECT conname || ': ' || pg_get_constraintdef(oid) FROM pg_constraint "
                + "WHERE conrelid = 'app.booking'::regclass AND contype = 'f'"
        );

    private static PreparedDirectory OnPostgreSql(params string[] texts) =>
        PreparedDirectory.Of(ReadableOf(texts), PostgreSqlMigrationDatabase.Instance);

    private static PreparedDirectory OnSqlite(params string[] texts) =>
        PreparedDirectory.Of(ReadableOf(texts), SqliteMigrationDatabase.Instance);

    private static ReadableDirectory ReadableOf(string[] texts)
    {
        var reading = ReadableDirectory.From(LanguageMigrations.Files(texts));

        return reading.Directory
            ?? throw new InvalidOperationException(
                string.Join('\n', reading.Diagnostics.Select(x => x.Message))
            );
    }

    private static async Task BaselineAsync(
        PreparedDirectory directory,
        Abstractions.Providers.IDataSource database
    )
    {
        var recorder = new MigrationRecorder(directory, database, AppliedDatabase.ToolVersion);
        var report = await recorder.BaselineAsync();

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(report.Notes).IsEmpty();
    }

    private static async Task<ApplyReport> ApplyAsync(
        PreparedDirectory directory,
        Abstractions.Providers.IDataSource database
    ) => await new MigrationApplier(database, AppliedDatabase.ToolVersion).ApplyAsync(directory);

    // The standing, with whatever is wrong or worth a word.
    private static async Task<string> StatusAsync(
        IMigrationDatabase database,
        Abstractions.Providers.IDataSource source,
        params string[] texts
    )
    {
        var status = await new MigrationStatusReader(ReadableOf(texts), database).ReadAsync(
            source,
            project: null
        );

        return string.Join(
            '\n',
            [$"{status.Standing}", .. status.Divergences.Select(x => x.Message), .. status.Warnings]
        );
    }
}
