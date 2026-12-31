using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Issue #68: <c>status</c>, <c>apply</c> and <c>baseline</c> report constraints declared by the applied migrations
/// that the live database lacks (<c>ORM645</c>), and warn on PostgreSQL <c>NOT VALID</c> constraints.
/// </summary>
public sealed class ConstraintDriftConformanceTests
{
    private const string BookingSchema = """
        create module app
        create entity Room {
          id: Int @primary
          name: String
        }
        create entity Booking {
          id: Int @primary
          room: Room
          day: String
          kind: String @one_of("standard", "vip")
          seats: Int @min(1) @max(20)
          note: String @length(2, 100)
          rules {
            unique(room, day)
            check(seats <= 10 || kind == "vip", name: "booking_vip_seats")
          }
        }
        """;

    private const string AllChecksSchema = """
        create module app
        create entity Item {
          id: Int @primary
          code: String(12) @regex("^[a-z]+$", name: "item_code_regex")
          amount: Int @min(0)
          rules {
            postgres::check("amount < 1000", language: "sql", name: "pg_cap")
            sqlite::check("amount < 1000", language: "sql", name: "sq_cap")
          }
        }
        """;

    private const string RoomAndBookingSchema = """
        create module app
        create entity Room {
          id: Int @primary
          code: String @unique
        }
        create entity Booking {
          id: Int @primary
          room: Room
          day: String
          kind: String @one_of("standard", "vip")
          rules {
            unique(room, day)
          }
        }
        """;

    [Test]
    [Arguments(
        "ALTER TABLE app.booking DROP CONSTRAINT booking_room_id_day_key",
        "booking_room_id_day_key",
        "ALTER TABLE \"app\".\"booking\" ADD CONSTRAINT \"booking_room_id_day_key\" UNIQUE (\"room_id\", \"day\");"
    )]
    [Arguments(
        "ALTER TABLE app.booking DROP CONSTRAINT booking_kind_oneof",
        "booking_kind_oneof",
        "ALTER TABLE \"app\".\"booking\" ADD CONSTRAINT \"booking_kind_oneof\" CHECK (\"kind\" IN ('standard', 'vip'));"
    )]
    [Arguments(
        "ALTER TABLE app.booking DROP CONSTRAINT booking_seats_min",
        "booking_seats_min",
        "ALTER TABLE \"app\".\"booking\" ADD CONSTRAINT \"booking_seats_min\" CHECK (\"seats\" >= 1);"
    )]
    [Arguments(
        "ALTER TABLE app.booking DROP CONSTRAINT booking_note_len",
        "booking_note_len",
        "ALTER TABLE \"app\".\"booking\" ADD CONSTRAINT \"booking_note_len\" CHECK (length(\"note\") >= 2 AND length(\"note\") <= 100);"
    )]
    [Arguments(
        "ALTER TABLE app.booking DROP CONSTRAINT booking_vip_seats",
        "booking_vip_seats",
        "ALTER TABLE \"app\".\"booking\" ADD CONSTRAINT \"booking_vip_seats\" CHECK (\"seats\" <= 10 OR \"kind\" = 'vip');"
    )]
    [Arguments(
        "ALTER TABLE app.booking DROP CONSTRAINT booking_room_id_fkey",
        "booking_room_id_fkey",
        "ALTER TABLE \"app\".\"booking\" ADD CONSTRAINT \"booking_room_id_fkey\" FOREIGN KEY (\"room_id\") REFERENCES \"app\".\"room\" (\"id\");"
    )]
    [Arguments(
        "ALTER TABLE app.booking DROP CONSTRAINT booking_pkey",
        "booking_pkey",
        "ALTER TABLE \"app\".\"booking\" ADD CONSTRAINT \"booking_pkey\" PRIMARY KEY (\"id\");"
    )]
    public async Task PostgreSql_reports_ORM645_and_actionable_SQL_when_a_constraint_is_dropped_one_at_a_time(
        string dropSql,
        string expectedConstraint,
        string fixSql
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, BookingSchema);

        await database.ExecuteAsync(dropSql);

        var status = await StatusAsync(database, BookingSchema);

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        var message = status.Divergences.Single().Message;

        await Assert
            .That(message)
            .Contains("\"app\".\"booking\"")
            .And.Contains(expectedConstraint)
            .And.Contains(fixSql);

        // Running the exact printed SQL brings status back to UpToDate with no warnings.
        await database.ExecuteAsync(fixSql);

        var resolved = await StatusAsync(database, BookingSchema);

        await Assert.That(resolved.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(resolved.Divergences).IsEmpty();
        await Assert.That(resolved.Warnings).IsEmpty();
    }

    [Test]
    public async Task Sqlite_reports_ORM645_when_each_constraint_kind_is_removed_one_at_a_time()
    {
        const string fullBooking = """
            CREATE TABLE "app.booking_new" (
              "id" INTEGER NOT NULL,
              "day" TEXT NOT NULL,
              "kind" TEXT NOT NULL,
              "seats" INTEGER NOT NULL,
              "note" TEXT NOT NULL,
              "room_id" INTEGER NOT NULL,
              {0}
            )
            """;

        const string pk = "CONSTRAINT \"booking_pkey\" PRIMARY KEY (\"id\")";

        const string unique =
            "CONSTRAINT \"booking_room_id_day_key\" UNIQUE (\"room_id\", \"day\")";

        const string oneOf =
            "CONSTRAINT \"booking_kind_oneof\" CHECK (\"kind\" IN ('standard', 'vip'))";

        const string min = "CONSTRAINT \"booking_seats_min\" CHECK (\"seats\" >= 1)";
        const string max = "CONSTRAINT \"booking_seats_max\" CHECK (\"seats\" <= 20)";

        const string len =
            "CONSTRAINT \"booking_note_len\" CHECK (length(\"note\") >= 2 AND length(\"note\") <= 100)";

        const string vipCheck =
            "CONSTRAINT \"booking_vip_seats\" CHECK (\"seats\" <= 10 OR \"kind\" = 'vip')";

        const string fk =
            "CONSTRAINT \"booking_room_id_fkey\" FOREIGN KEY (\"room_id\") REFERENCES \"app.room\" (\"id\")";

        var all = new (string Name, string Clause, bool IsCheck)[]
        {
            ("booking_pkey", pk, false),
            ("booking_room_id_day_key", unique, false),
            ("booking_kind_oneof", oneOf, true),
            ("booking_seats_min", min, true),
            ("booking_note_len", len, true),
            ("booking_vip_seats", vipCheck, true),
            ("booking_room_id_fkey", fk, false),
        };

        var fullClauses = new[] { pk, unique, oneOf, min, max, len, vipCheck, fk };

        foreach (var (name, omitted, isCheck) in all)
        {
            await using var sqlite = SqliteAppliedDatabase.Create();
            await sqlite.AppliesAsync(BookingSchema);

            var kept = string.Join(", ", fullClauses.Where(x => x != omitted));

            await sqlite.ExecuteAsync(
                $"""
                PRAGMA foreign_keys = OFF;
                BEGIN;
                {string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    fullBooking,
                    kept
                )};
                DROP TABLE "app.booking";
                ALTER TABLE "app.booking_new" RENAME TO "app.booking";
                COMMIT;
                PRAGMA foreign_keys = ON;
                """
            );

            var status = await StatusAsync(sqlite, BookingSchema);

            await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
            await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

            var message = status.Divergences.Single().Message;

            await Assert
                .That(message)
                .Contains("\"app.booking\"")
                .And.Contains(name)
                .And.Contains("PRAGMA foreign_keys = OFF before BEGIN");

            if (isCheck)
            {
                await Assert.That(message).Contains("another name").And.Contains("name:");
            }
        }
    }

    [Test]
    public async Task Same_primary_key_unique_and_foreign_key_under_another_name_are_not_missing_on_both_databases()
    {
        const string schema = """
            create module app
            create entity Room {
              id: Int @primary
              code: String @unique
            }
            create entity Booking {
              tenant_id: Int
              seq: Int
              room: Room
              day: String
              rules {
                primary(tenant_id, seq)
                unique(room, day)
              }
            }
            """;

        // PostgreSQL: completely different constraint names, same columns in order.
        await using var pg = await AppliedDatabase.CreateAsync();

        await pg.ExecuteAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.room (
              id integer NOT NULL CONSTRAINT pk_custom_room PRIMARY KEY,
              code text NOT NULL CONSTRAINT uq_custom_code UNIQUE
            );
            CREATE TABLE app.booking (
              tenant_id integer NOT NULL,
              seq integer NOT NULL,
              room_id integer NOT NULL,
              day text NOT NULL,
              CONSTRAINT pk_custom_booking PRIMARY KEY (tenant_id, seq),
              CONSTRAINT uq_custom_booking_day UNIQUE (room_id, day),
              CONSTRAINT fk_custom_booking_room FOREIGN KEY (room_id) REFERENCES app.room (id)
            );
            """
        );

        var pgBaseline = await new MigrationRecorder(
            Directory(schema),
            pg.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(pgBaseline.Refusal).IsNull();
        await Assert.That(pgBaseline.Notes).IsEmpty();

        var pgStatus = await StatusAsync(pg, schema);

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(pgStatus.Divergences).IsEmpty();
        await Assert.That(pgStatus.Warnings).IsEmpty();

        // SQLite: unnamed constraints, same columns in order.
        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.room" (
              id INTEGER NOT NULL PRIMARY KEY,
              code TEXT NOT NULL UNIQUE
            );
            CREATE TABLE "app.booking" (
              tenant_id INTEGER NOT NULL,
              seq INTEGER NOT NULL,
              room_id INTEGER NOT NULL REFERENCES "app.room" (id),
              day TEXT NOT NULL,
              PRIMARY KEY (tenant_id, seq),
              UNIQUE (room_id, day)
            );
            """
        );

        var sqBaseline = await new MigrationRecorder(
            SqliteDirectory(schema),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(sqBaseline.Refusal).IsNull();
        await Assert.That(sqBaseline.Notes).IsEmpty();

        var sqStatus = await StatusAsync(sq, schema);

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(sqStatus.Divergences).IsEmpty();
        await Assert.That(sqStatus.Warnings).IsEmpty();
    }

    [Test]
    public async Task Swapped_column_order_of_primary_key_or_unique_reports_ORM645_and_actionable_remedy_on_both_databases()
    {
        const string schema = """
            create module app
            create entity Slot {
              a: Int
              b: Int
              x: Int
              y: Int
              rules {
                primary(a, b)
                unique(x, y)
              }
            }
            """;

        // PostgreSQL: existing PK (b, a) under custom name and UNIQUE (y, x) under same name -> executable DROP+ADD SQL.
        await using var pg = await AppliedDatabase.CreateAsync();

        await pg.ExecuteAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.slot (
              a integer NOT NULL,
              b integer NOT NULL,
              x integer NOT NULL,
              y integer NOT NULL,
              CONSTRAINT slot_wrong_pk PRIMARY KEY (b, a),
              CONSTRAINT slot_x_y_key UNIQUE (y, x)
            );
            """
        );

        await new MigrationRecorder(
            Directory(schema),
            pg.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        var pgStatus = await StatusAsync(pg, schema);

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(pgStatus.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        const string fixPk =
            "ALTER TABLE \"app\".\"slot\" DROP CONSTRAINT \"slot_wrong_pk\", "
            + "ADD CONSTRAINT \"slot_pkey\" PRIMARY KEY (\"a\", \"b\");";

        const string fixUnique =
            "ALTER TABLE \"app\".\"slot\" DROP CONSTRAINT \"slot_x_y_key\", "
            + "ADD CONSTRAINT \"slot_x_y_key\" UNIQUE (\"x\", \"y\");";

        await Assert
            .That(pgStatus.Divergences.Single().Message)
            .Contains("primary key over \"a\", \"b\"")
            .And.Contains(fixPk)
            .And.Contains("unique constraint over \"x\", \"y\"")
            .And.Contains(fixUnique);

        await pg.ExecuteAsync(fixPk + "\n" + fixUnique);

        var pgResolved = await StatusAsync(pg, schema);

        await Assert.That(pgResolved.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(pgResolved.Divergences).IsEmpty();

        // SQLite: PK (b, a) and UNIQUE (y, x) -> both missing.
        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.slot" (
              a INTEGER NOT NULL,
              b INTEGER NOT NULL,
              x INTEGER NOT NULL,
              y INTEGER NOT NULL,
              PRIMARY KEY (b, a),
              UNIQUE (y, x)
            );
            """
        );

        await new MigrationRecorder(
            SqliteDirectory(schema),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        var sqStatus = await StatusAsync(sq, schema);

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(sqStatus.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        await Assert
            .That(sqStatus.Divergences.Single().Message)
            .Contains("primary key over \"a\", \"b\"")
            .And.Contains("unique constraint over \"x\", \"y\"");
    }

    [Test]
    public async Task Dialect_specific_checks_and_regex_and_size_checks_are_checked_only_on_their_database()
    {
        await using var pg = await AppliedDatabase.CreateAsync();
        await using var sq = SqliteAppliedDatabase.Create();
        await ApplyAsync(pg, AllChecksSchema);
        await sq.AppliesAsync(AllChecksSchema);

        // Freshly migrated: both are UpToDate with no warnings (pg ignores sq_cap and size check; sq ignores pg_cap and regex).
        var pgClean = await StatusAsync(pg, AllChecksSchema);
        var sqClean = await StatusAsync(sq, AllChecksSchema);

        await Assert.That(pgClean.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(pgClean.Warnings).IsEmpty();
        await Assert.That(sqClean.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(sqClean.Warnings).IsEmpty();

        // PostgreSQL: dropping pg_cap and item_code_regex reports ORM645 for each.
        await pg.ExecuteAsync(
            "ALTER TABLE app.item DROP CONSTRAINT pg_cap, DROP CONSTRAINT item_code_regex;"
        );

        var pgMissing = await StatusAsync(pg, AllChecksSchema);

        await Assert.That(pgMissing.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(pgMissing.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        await Assert
            .That(pgMissing.Divergences.Single().Message)
            .Contains("\"pg_cap\"")
            .And.Contains("\"item_code_regex\"")
            .And.Contains("name:");

        // SQLite: rebuilding without sq_cap and item_code_size reports ORM645 for both, and NOT for pg_cap or item_code_regex.
        await sq.ExecuteAsync(
            """
            PRAGMA foreign_keys = OFF;
            BEGIN;
            CREATE TABLE "app.item_new" (
              "id" INTEGER NOT NULL PRIMARY KEY,
              "code" TEXT NOT NULL,
              "amount" INTEGER NOT NULL,
              CONSTRAINT "item_amount_min" CHECK ("amount" >= 0)
            );
            DROP TABLE "app.item";
            ALTER TABLE "app.item_new" RENAME TO "app.item";
            COMMIT;
            PRAGMA foreign_keys = ON;
            """
        );

        var sqMissing = await StatusAsync(sq, AllChecksSchema);

        await Assert.That(sqMissing.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(sqMissing.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        var sqMessage = sqMissing.Divergences.Single().Message;

        await Assert
            .That(sqMessage)
            .Contains("\"sq_cap\"")
            .And.Contains("\"item_code_size\"")
            .And.DoesNotContain("pg_cap")
            .And.DoesNotContain("item_code_regex");
    }

    [Test]
    public async Task Check_is_matched_by_name_alone_and_Sqlite_ignores_comments_and_string_literals()
    {
        const string schema = """
            create module app
            create entity Note {
              id: Int @primary
              score: Int @min(0, name: "score_ok")
              label: String
            }
            """;

        // PostgreSQL: check with same name but rewritten expression is NOT missing.
        await using var pg = await AppliedDatabase.CreateAsync();

        await pg.ExecuteAsync(
            """
            CREATE SCHEMA app;
            CREATE TABLE app.note (
              id integer PRIMARY KEY,
              score integer NOT NULL,
              label text NOT NULL,
              CONSTRAINT score_ok CHECK (score > -1)
            );
            """
        );

        await new MigrationRecorder(
            Directory(schema),
            pg.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        var pgStatus = await StatusAsync(pg, schema);

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(pgStatus.Divergences).IsEmpty();

        // SQLite: decoy comment and string literal with CONSTRAINT "score_ok" CHECK (...) must NOT satisfy the check.
        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.note" (
              id INTEGER NOT NULL PRIMARY KEY,
              score INTEGER NOT NULL,
              -- CONSTRAINT "score_ok" CHECK (score >= 0)
              label TEXT NOT NULL DEFAULT 'CONSTRAINT "score_ok" CHECK (score >= 0)'
            );
            """
        );

        await new MigrationRecorder(
            SqliteDirectory(schema),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        var sqStatus = await StatusAsync(sq, schema);

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(sqStatus.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        await Assert
            .That(sqStatus.Divergences.Single().Message)
            .Contains("\"score_ok\"")
            .And.Contains("another name")
            .And.Contains("name:");
    }

    [Test]
    public async Task PostgreSql_warns_on_NOT_VALID_check_and_foreign_key_without_diverging()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, BookingSchema);

        await database.ExecuteAsync(
            """
            ALTER TABLE app.booking DROP CONSTRAINT booking_kind_oneof;
            ALTER TABLE app.booking ADD CONSTRAINT booking_kind_oneof
              CHECK (kind IN ('standard', 'vip')) NOT VALID;
            ALTER TABLE app.booking DROP CONSTRAINT booking_room_id_fkey;
            ALTER TABLE app.booking ADD CONSTRAINT fk_custom_room
              FOREIGN KEY (room_id) REFERENCES app.room (id) NOT VALID;
            """
        );

        var status = await StatusAsync(database, BookingSchema);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Warnings.Count).IsEqualTo(2);

        var warnings = string.Join('\n', status.Warnings);

        await Assert
            .That(warnings)
            .Contains("booking_kind_oneof")
            .And.Contains("NOT VALID")
            .And.Contains(
                "ALTER TABLE \"app\".\"booking\" VALIDATE CONSTRAINT \"booking_kind_oneof\";"
            )
            .And.Contains("fk_custom_room")
            .And.Contains(
                "ALTER TABLE \"app\".\"booking\" VALIDATE CONSTRAINT \"fk_custom_room\";"
            );

        // Validating both clears every warning.
        await database.ExecuteAsync(
            """
            ALTER TABLE "app"."booking" VALIDATE CONSTRAINT "booking_kind_oneof";
            ALTER TABLE "app"."booking" VALIDATE CONSTRAINT "fk_custom_room";
            """
        );

        var validated = await StatusAsync(database, BookingSchema);

        await Assert.That(validated.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(validated.Divergences).IsEmpty();
        await Assert.That(validated.Warnings).IsEmpty();
    }

    // Issue #298: 'ON CONFLICT' refuses a deferrable constraint, whatever its INITIALLY says.
    [Test]
    [Arguments(
        "booking_room_id_day_key",
        "UNIQUE (room_id, day) DEFERRABLE INITIALLY DEFERRED",
        "booking_room_id_day_key",
        "UNIQUE (\"room_id\", \"day\")"
    )]
    [Arguments(
        "booking_room_id_day_key",
        "UNIQUE (room_id, day) DEFERRABLE INITIALLY IMMEDIATE",
        "by_hand",
        "UNIQUE (\"room_id\", \"day\")"
    )]
    [Arguments(
        "booking_pkey",
        "PRIMARY KEY (id) DEFERRABLE INITIALLY DEFERRED",
        "by_hand",
        "PRIMARY KEY (\"id\")"
    )]
    [Arguments(
        "booking_pkey",
        "PRIMARY KEY (id) DEFERRABLE INITIALLY IMMEDIATE",
        "booking_pkey",
        "PRIMARY KEY (\"id\")"
    )]
    public async Task PostgreSql_status_tells_a_deferrable_key_from_the_declared_one(
        string declaredName,
        string byHand,
        string nameByHand,
        string declared
    )
    {
        var fixSql =
            $"ALTER TABLE \"app\".\"booking\" DROP CONSTRAINT \"{nameByHand}\", "
            + $"ADD CONSTRAINT \"{declaredName}\" {declared};";

        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, RoomAndBookingSchema);

        await database.ExecuteAsync(
            $"ALTER TABLE app.booking DROP CONSTRAINT {declaredName}, ADD CONSTRAINT {nameByHand} {byHand}"
        );

        var status = await StatusAsync(database, RoomAndBookingSchema);

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        await Assert
            .That(status.Divergences.Single().Message)
            .Contains($"\"{declaredName}\"")
            .And.Contains("it is deferrable, and the declared one is not")
            .And.Contains(fixSql);

        await database.ExecuteAsync(fixSql);

        var resolved = await StatusAsync(database, RoomAndBookingSchema);

        await Assert.That(resolved.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(resolved.Warnings).IsEmpty();
    }

    [Test]
    public async Task PostgreSql_apply_and_baseline_tell_a_deferrable_key_from_the_declared_one()
    {
        const string later = "alter entity Booking { add remark: String? }";

        const string byHand = """
            ALTER TABLE app.booking DROP CONSTRAINT booking_pkey,
              ADD CONSTRAINT booking_pkey PRIMARY KEY (id) DEFERRABLE;
            ALTER TABLE app.booking DROP CONSTRAINT booking_room_id_day_key,
              ADD CONSTRAINT booking_room_id_day_key UNIQUE (room_id, day) DEFERRABLE;
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, RoomAndBookingSchema);
        await database.ExecuteAsync(byHand);

        // Why it is another one, though it is checked by each statement.
        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO app.booking (id, room_id, day, kind) VALUES (1, 1, 'mon', 'vip') "
                        + "ON CONFLICT DO NOTHING"
                )
            )
            .Throws<Exception>()
            .WithMessageContaining("ON CONFLICT does not support deferrable");

        var applied = await ApplyAsync(database, RoomAndBookingSchema, later);

        // The same tables, in a database that no migration was recorded in.
        await database.ExecuteAsync("DROP SCHEMA goodb CASCADE");

        var baseline = await new MigrationRecorder(
            Directory(RoomAndBookingSchema, later),
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(baseline.Refusal?.Message).IsNull();

        using (Assert.Multiple())
        {
            await Assert
                .That(applied.Notes.Count(x => x.Contains("it is deferrable")))
                .IsEqualTo(2);

            await Assert
                .That(baseline.Notes.Count(x => x.Contains("it is deferrable")))
                .IsEqualTo(2);
        }
    }

    // Another one over the same columns, whose name comes first, is not the one to make again.
    [Test]
    public async Task PostgreSql_makes_again_the_deferrable_unique_that_has_the_declared_name()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, RoomAndBookingSchema);

        await database.ExecuteAsync(
            """
            ALTER TABLE app.booking DROP CONSTRAINT booking_room_id_day_key,
              ADD CONSTRAINT a_first UNIQUE (room_id, day) DEFERRABLE,
              ADD CONSTRAINT booking_room_id_day_key UNIQUE (room_id, day) DEFERRABLE;
            """
        );

        var message = (await StatusAsync(database, RoomAndBookingSchema))
            .Divergences.Single()
            .Message;

        await database.ExecuteAsync(
            message[(message.IndexOf("Run: ", StringComparison.Ordinal) + 5)..]
        );

        var resolved = await StatusAsync(database, RoomAndBookingSchema);

        await Assert.That(resolved.Standing).IsEqualTo(Standing.UpToDate);
    }

    // The deferrable one is then one more than the schema declares, and what only the database has is not compared, though
    // 'on conflict' refuses this one too.
    [Test]
    public async Task PostgreSql_takes_the_declared_unique_where_a_deferrable_one_is_beside_it()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, RoomAndBookingSchema);

        await database.ExecuteAsync(
            "ALTER TABLE app.booking ADD CONSTRAINT a_first UNIQUE (room_id, day) DEFERRABLE"
        );

        var status = await StatusAsync(database, RoomAndBookingSchema);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
    }

    [Test]
    public async Task Foreign_key_with_when_deleted_reports_ORM645_when_missing_on_both_databases()
    {
        const string schema = """
            create module app
            create entity Account { id: Int @primary }
            create entity Contract {
              id: Int @primary
              account: Account @when_deleted(delete)
            }
            """;

        await using var pg = await AppliedDatabase.CreateAsync();
        await ApplyAsync(pg, schema);
        await pg.ExecuteAsync("ALTER TABLE app.contract DROP CONSTRAINT contract_account_id_fkey;");

        var pgStatus = await StatusAsync(pg, schema);

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(pgStatus.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        await Assert
            .That(pgStatus.Divergences.Single().Message)
            .Contains("ON DELETE CASCADE")
            .And.Contains("ADD CONSTRAINT \"contract_account_id_fkey\"");

        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.account" (id INTEGER NOT NULL PRIMARY KEY);
            CREATE TABLE "app.contract" (id INTEGER NOT NULL PRIMARY KEY, account_id INTEGER NOT NULL);
            """
        );

        await new MigrationRecorder(
            SqliteDirectory(schema),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync();

        var sqStatus = await StatusAsync(sq, schema);

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(sqStatus.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        await Assert
            .That(sqStatus.Divergences.Single().Message)
            .Contains("ON DELETE CASCADE")
            .And.Contains("contract_account_id_fkey");
    }

    [Test]
    public async Task Extra_database_constraints_and_external_entities_are_not_reported_and_collection_tables_are_checked()
    {
        const string schema = """
            create module app
            external entity Legacy {
              id: Int @primary
              code: String @unique
            }
            create entity Product {
              id: Int @primary
              tags: Set<String>(table: "product_tags")
              lines: List<record { label: String; qty: Int @min(1) }>(table: "product_lines")
            }
            """;

        // PostgreSQL: external table has no PK/unique; product has extra unique & check; drop product_lines check & product_tags PK.
        await using var pg = await AppliedDatabase.CreateAsync();

        await pg.ExecuteAsync(
            "CREATE SCHEMA app; CREATE TABLE app.legacy (id integer, code text);"
        );

        await ApplyAsync(pg, schema);

        await pg.ExecuteAsync(
            """
            ALTER TABLE app.product ADD CONSTRAINT extra_product_check CHECK (id > 0);
            ALTER TABLE app.product_tags DROP CONSTRAINT product_tags_pkey;
            ALTER TABLE app.product_lines DROP CONSTRAINT product_lines_qty_min;
            """
        );

        var pgStatus = await StatusAsync(pg, schema);

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(pgStatus.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        var pgMessage = pgStatus.Divergences.Single().Message;

        await Assert
            .That(pgMessage)
            .Contains("\"app\".\"product_tags\"")
            .And.Contains("product_tags_pkey")
            .And.Contains("\"app\".\"product_lines\"")
            .And.Contains("product_lines_qty_min")
            .And.DoesNotContain("legacy")
            .And.DoesNotContain("extra_product_check");

        // SQLite: external table has no PK/unique; product has extra check; rebuild product_tags without PK and product_lines without qty check.
        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync("CREATE TABLE \"app.legacy\" (id INTEGER, code TEXT);");
        await sq.AppliesAsync(schema);

        await sq.ExecuteAsync(
            """
            PRAGMA foreign_keys = OFF;
            BEGIN;
            CREATE TABLE "app.product_new" (id INTEGER NOT NULL PRIMARY KEY, CONSTRAINT extra_check CHECK (id > 0));
            DROP TABLE "app.product";
            ALTER TABLE "app.product_new" RENAME TO "app.product";
            CREATE TABLE "product_tags_new" (product_id INTEGER NOT NULL REFERENCES "app.product" (id) ON DELETE CASCADE, value TEXT NOT NULL);
            DROP TABLE "product_tags";
            ALTER TABLE "product_tags_new" RENAME TO "product_tags";
            CREATE TABLE "product_lines_new" (
              product_id INTEGER NOT NULL REFERENCES "app.product" (id) ON DELETE CASCADE,
              position INTEGER NOT NULL,
              label TEXT NOT NULL,
              qty INTEGER NOT NULL,
              PRIMARY KEY (product_id, position)
            );
            DROP TABLE "product_lines";
            ALTER TABLE "product_lines_new" RENAME TO "product_lines";
            COMMIT;
            PRAGMA foreign_keys = ON;
            """
        );

        var sqStatus = await StatusAsync(sq, schema);

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(sqStatus.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        var sqMessage = sqStatus.Divergences.Single().Message;

        await Assert
            .That(sqMessage)
            .Contains("\"product_tags\"")
            .And.Contains("product_tags_pkey")
            .And.Contains("\"product_lines\"")
            .And.Contains("product_lines_qty_min")
            .And.DoesNotContain("legacy")
            .And.DoesNotContain("extra_check");
    }

    [Test]
    public async Task Apply_and_baseline_warn_about_missing_constraints_even_without_indexes_policies_or_foreign_keys()
    {
        const string first = """
            create module app
            create entity Tag {
              id: Int @primary
              code: String @unique
            }
            """;

        const string second = "alter entity Tag { add note: String? }";

        // PostgreSQL: apply runs and warns in Notes; baseline records and lists in Notes.
        await using var pg = await AppliedDatabase.CreateAsync();
        await ApplyAsync(pg, first);
        await pg.ExecuteAsync("ALTER TABLE app.tag DROP CONSTRAINT tag_code_key;");

        var pgApplied = await ApplyAsync(pg, first, second);

        await Assert.That(pgApplied.Notes.Single()).Contains("tag_code_key");

        await using var pgBase = await AppliedDatabase.CreateAsync();

        await pgBase.ExecuteAsync(
            "CREATE SCHEMA app; CREATE TABLE app.tag (id integer PRIMARY KEY, code text NOT NULL);"
        );

        var pgBaseline = await new MigrationRecorder(
            Directory(first),
            pgBase.DataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(pgBaseline.Refusal).IsNull();
        await Assert.That(pgBaseline.Notes.Single()).Contains("tag_code_key");

        // SQLite: apply runs and warns in Notes; baseline records and lists in Notes (and partial unique index does NOT satisfy @unique).
        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            """
            CREATE TABLE "app.tag" (id INTEGER NOT NULL PRIMARY KEY, code TEXT NOT NULL);
            CREATE UNIQUE INDEX partial_code ON "app.tag" (code) WHERE code != '';
            """
        );

        var sqBaseline = await new MigrationRecorder(
            SqliteDirectory(first, second),
            sq.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync(through: 1);

        await Assert.That(sqBaseline.Refusal).IsNull();
        await Assert.That(sqBaseline.Notes.Single()).Contains("tag_code_key");

        var sqApplied = await sq.ApplyAsync(first, second);

        await Assert.That(sqApplied.Refusal).IsNull();
        await Assert.That(sqApplied.Notes.Single()).Contains("tag_code_key");
    }

    [Test]
    public async Task PostgreSql_constraint_lookup_uses_a_single_query_for_all_tables()
    {
        const string multiTable = """
            create module app
            create entity A { id: Int @primary; code: String @unique }
            create entity B { id: Int @primary; a: A; n: Int @min(0) }
            create entity C { id: Int @primary; b: B; label: String @max_length(50) }
            create entity D { id: Int @primary; c: C; kind: String @one_of("x", "y") }
            create entity E { id: Int @primary; d: D; tags: Set<String>(table: "e_tags") }
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, multiTable);

        var prepared = Directory(multiTable);

        var tables = prepared.TablesAfter([
            .. prepared.InFileOrder.Migrations.Select(x => x.File.Name),
        ]);

        await Assert.That(tables.Count).IsEqualTo(6);

        await using var inner = await database.DataSource.OpenAsync();
        await using var counting = new CountingSession(inner);

        var review = await new PostgreSqlConstraintLookup(counting).ReviewAsync(tables, default);

        await Assert.That(counting.QueryCount).IsEqualTo(1);
        await Assert.That(review.Constraints.Missing).IsEmpty();
        await Assert.That(review.Constraints.Warnings).IsEmpty();
        await Assert.That(review.ForeignKeys.Mismatched).IsEmpty();
        await Assert.That(review.ForeignKeys.Warnings).IsEmpty();
    }

    [Test]
    [MethodDataSource(nameof(Projects))]
    public async Task Every_test_project_schema_migrated_to_PostgreSql_reports_no_missing_constraints(
        string project
    )
    {
        var text = await File.ReadAllTextAsync(
            Path.Combine(
                RepositorySchemas.Root,
                "tests/Goodb.Language.Tests/Replay/Schemas",
                $"{Path.GetFileName(project)}.goml"
            )
        );

        var prepared = Directory(text);
        await using var database = await AppliedDatabase.CreateAsync();

        await ViewsOfAnother.MakeAsync(database, prepared);

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            prepared,
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message ?? string.Empty).IsEqualTo(string.Empty);

        var status = await new MigrationStatusReader(
            prepared.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Warnings).IsEmpty();
    }

    [Test]
    [MethodDataSource(nameof(Projects))]
    public async Task Every_test_project_schema_migrated_to_Sqlite_reports_no_missing_constraints(
        string project
    )
    {
        var text = await File.ReadAllTextAsync(
            Path.Combine(
                RepositorySchemas.Root,
                "tests/Goodb.Language.Tests/Replay/Schemas",
                $"{Path.GetFileName(project)}.goml"
            )
        );

        var prepared = SqliteDirectory(text);
        await using var database = SqliteAppliedDatabase.Create();

        await ViewsOfAnother.MakeAsync(database, prepared);

        var report = await database.ApplyAsync(prepared);

        await Assert.That(report.Refusal?.Message ?? string.Empty).IsEqualTo(string.Empty);

        var status = await new MigrationStatusReader(
            prepared.Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Warnings).IsEmpty();
    }

    [Test]
    public async Task A_table_that_is_not_there_has_no_missing_constraints_on_both_databases()
    {
        await using var pg = await AppliedDatabase.CreateAsync();
        await ApplyAsync(pg, RoomAndBookingSchema);

        await pg.ExecuteAsync(
            "DROP TABLE app.booking; ALTER TABLE app.room DROP CONSTRAINT room_code_key;"
        );

        var pgStatus = await StatusAsync(pg, RoomAndBookingSchema);

        await Assert
            .That(pgStatus.Divergences.Select(x => x.Code))
            .IsEquivalentTo(["ORM665", "ORM645"]);

        await Assert
            .That(pgStatus.Divergences[1].Message)
            .Contains("room_code_key")
            .And.DoesNotContain("\"app\".\"booking\"");

        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(RoomAndBookingSchema);

        await sq.ExecuteAsync(
            """
            PRAGMA foreign_keys = OFF;
            BEGIN;
            DROP TABLE "app.booking";
            CREATE TABLE "app.room_new" (id INTEGER NOT NULL, code TEXT NOT NULL, CONSTRAINT room_pkey PRIMARY KEY (id));
            DROP TABLE "app.room";
            ALTER TABLE "app.room_new" RENAME TO "app.room";
            COMMIT;
            PRAGMA foreign_keys = ON;
            """
        );

        var sqStatus = await StatusAsync(sq, RoomAndBookingSchema);

        await Assert
            .That(sqStatus.Divergences.Select(x => x.Code))
            .IsEquivalentTo(["ORM665", "ORM645"]);

        await Assert
            .That(sqStatus.Divergences[1].Message)
            .Contains("room_code_key")
            .And.DoesNotContain("\"app.booking\"");
    }

    [Test]
    public async Task A_table_with_no_constraint_at_all_misses_every_one_on_both_databases()
    {
        await using var pg = await AppliedDatabase.CreateAsync();
        await ApplyAsync(pg, RoomAndBookingSchema);

        await pg.ExecuteAsync(
            "DROP TABLE app.booking; CREATE TABLE app.booking (id integer, room_id integer, day text, kind text);"
        );

        var pgStatus = await StatusAsync(pg, RoomAndBookingSchema);

        await Assert.That(pgStatus.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        await Assert
            .That(pgStatus.Divergences.Single().Message)
            .Contains("booking_pkey")
            .And.Contains("booking_room_id_day_key")
            .And.Contains("booking_kind_oneof")
            .And.Contains("booking_room_id_fkey");

        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(RoomAndBookingSchema);

        await sq.ExecuteAsync(
            """
            DROP TABLE "app.booking";
            CREATE TABLE "app.booking" (id INTEGER, room_id INTEGER, day TEXT, kind TEXT);
            """
        );

        var sqStatus = await StatusAsync(sq, RoomAndBookingSchema);

        await Assert.That(sqStatus.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM645"]);

        await Assert
            .That(sqStatus.Divergences.Single().Message)
            .Contains("booking_pkey")
            .And.Contains("booking_room_id_day_key")
            .And.Contains("booking_kind_oneof")
            .And.Contains("booking_room_id_fkey");
    }

    [Test]
    public async Task A_reference_to_a_table_that_is_not_there_is_still_missing_on_both_databases()
    {
        await using var pg = await AppliedDatabase.CreateAsync();
        await ApplyAsync(pg, RoomAndBookingSchema);

        await pg.ExecuteAsync("DROP TABLE app.room CASCADE;");

        var pgStatus = await StatusAsync(pg, RoomAndBookingSchema);

        await Assert
            .That(pgStatus.Divergences.Select(x => x.Code))
            .IsEquivalentTo(["ORM665", "ORM645"]);

        await Assert
            .That(pgStatus.Divergences[1].Message)
            .Contains("booking_room_id_fkey")
            .And.DoesNotContain("room_pkey")
            .And.DoesNotContain("room_code_key");

        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(RoomAndBookingSchema);

        await sq.ExecuteAsync(
            """
            PRAGMA foreign_keys = OFF;
            BEGIN;
            CREATE TABLE "app.booking_new" (
              id INTEGER NOT NULL,
              room_id INTEGER NOT NULL,
              day TEXT NOT NULL,
              kind TEXT NOT NULL,
              CONSTRAINT booking_pkey PRIMARY KEY (id),
              CONSTRAINT booking_room_id_day_key UNIQUE (room_id, day),
              CONSTRAINT booking_kind_oneof CHECK (kind IN ('standard', 'vip'))
            );
            DROP TABLE "app.booking";
            ALTER TABLE "app.booking_new" RENAME TO "app.booking";
            DROP TABLE "app.room";
            COMMIT;
            PRAGMA foreign_keys = ON;
            """
        );

        var sqStatus = await StatusAsync(sq, RoomAndBookingSchema);

        await Assert
            .That(sqStatus.Divergences.Select(x => x.Code))
            .IsEquivalentTo(["ORM665", "ORM645"]);

        await Assert
            .That(sqStatus.Divergences[1].Message)
            .Contains("booking_room_id_fkey")
            .And.DoesNotContain("room_pkey")
            .And.DoesNotContain("room_code_key");
    }

    public static IEnumerable<string> Projects() => RepositorySchemas.Projects;

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    )
    {
        var report = await new MigrationApplier(
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory(texts));

        await Assert.That(report.Refusal?.Message).IsNull();

        return report;
    }

    private static async Task<MigrationStatus> StatusAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationStatusReader(
            Directory(texts).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);

    private static async Task<MigrationStatus> StatusAsync(
        SqliteAppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationStatusReader(
            SqliteDirectory(texts).Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);
}
