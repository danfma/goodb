using System.Data.Common;
using Goodb.Abstractions.Migrations;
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
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 076: the migrations over foreign keys that no reference declares, written by hand and by <c>create</c>, on
/// PostgreSQL and SQLite. Each case applies the files and compares the database with one that the schema makes at once.
/// </summary>
public sealed class DeclaredForeignKeyMigrationConformanceTests
{
    private const string Targets =
        "@primary(tenant_id, id) entity Student { tenant_id: Int; id: Int; } "
        + "@unique(tenant_id, code) entity Room { id: Int @primary; tenant_id: Int; code: Int; } ";

    private const string Members =
        "id: Int @primary; tenant_id: Int; student_id: Int; code: Int?; ";

    private const string Student = "@foreign_key(tenant_id, student_id) -> Student(tenant_id, id)";

    private const string Bare = Targets + "entity Booking { " + Members + "}";

    private const string Keys =
        "SELECT pg_get_constraintdef(oid) FROM pg_constraint "
        + "WHERE conrelid = 'school.booking'::regclass AND contype = 'f' ORDER BY 1";

    private const string StudentKey =
        "FOREIGN KEY (tenant_id, student_id) REFERENCES school.student(tenant_id, id)";

    [Test]
    public async Task Create_writes_the_keys_of_a_new_entity_and_finds_nothing_more()
    {
        var project = Booking(
            Student
                + " @foreign_key(tenant_id, code, on_delete: \"cascade\") -> Room(tenant_id, code)"
        );

        var first = Authored(SchemaState.Empty, project);

        await Assert.That(first).Contains(Student);
        await Assert.That(Authored(Replayed(first), project)).IsEmpty();

        await using var database = await AppliesAsync(first);

        await Assert
            .That(await database.RowsAsync(Keys))
            .IsEquivalentTo([
                "FOREIGN KEY (tenant_id, code) REFERENCES school.room(tenant_id, code) ON DELETE CASCADE",
                StudentKey,
            ]);
    }

    [Test]
    public async Task Create_adds_changes_and_removes_a_key_over_existing_rows()
    {
        var first = Authored(SchemaState.Empty, Bare);
        var added = Authored(Replayed(first), Booking(Student));

        var changed = Authored(
            Replayed(first, added),
            Booking("@foreign_key(tenant_id, student_id, on_delete: \"restrict\") -> Student")
        );

        var removed = Authored(Replayed(first, added, changed), Bare);

        await Assert.That(added).Contains("add " + Student);
        await Assert.That(changed).Contains("remove " + Student);
        await Assert.That(changed).Contains("on_delete: \"restrict\"");
        await Assert.That(removed).Contains("remove @foreign_key");

        // PostgreSQL: apply step by step over a database with rows.
        await using var pg = await AppliedDatabase.CreateAsync();
        await ApplyAsync(pg, first);

        await pg.ExecuteAsync(
            "INSERT INTO school.student (tenant_id, id) VALUES (1, 7); "
                + "INSERT INTO school.booking (id, tenant_id, student_id) VALUES (1, 1, 7)"
        );

        await ApplyAsync(pg, first, added);
        await Assert.That(await pg.RowsAsync(Keys)).IsEquivalentTo([StudentKey]);

        await Assert
            .That(async () =>
                await pg.ExecuteAsync(
                    "INSERT INTO school.booking (id, tenant_id, student_id) VALUES (2, 1, 99)"
                )
            )
            .Throws<DbException>();

        await ApplyAsync(pg, first, added, changed);

        await Assert
            .That(await pg.RowsAsync(Keys))
            .IsEquivalentTo([StudentKey + " ON DELETE RESTRICT"]);

        await ApplyAsync(pg, first, added, changed, removed);
        await Assert.That(await pg.RowsAsync(Keys)).IsEmpty();

        // After removal, inserting an unreferenced row and deleting the student both succeed.
        await pg.ExecuteAsync(
            "INSERT INTO school.booking (id, tenant_id, student_id) VALUES (2, 1, 99); "
                + "DELETE FROM school.student WHERE tenant_id = 1 AND id = 7"
        );

        await Assert
            .That(await pg.RowsAsync("SELECT count(*) FROM school.booking"))
            .IsEquivalentTo(["2"]);

        // SQLite: apply step by step over a database with rows.
        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(first);

        await sq.ExecuteAsync(
            "INSERT INTO \"school.student\" (tenant_id, id) VALUES (1, 7); "
                + "INSERT INTO \"school.booking\" (id, tenant_id, student_id) VALUES (1, 1, 7)"
        );

        await sq.AppliesAsync(first, added);
        await Assert.That(await sq.DifferenceAsync(first, added)).IsEmpty();

        await sq.AppliesAsync(first, added, changed);
        await Assert.That(await sq.DifferenceAsync(first, added, changed)).IsEmpty();

        await sq.AppliesAsync(first, added, changed, removed);
        await Assert.That(await sq.DifferenceAsync(first, added, changed, removed)).IsEmpty();

        await sq.ExecuteAsync(
            "PRAGMA foreign_keys = ON; "
                + "INSERT INTO \"school.booking\" (id, tenant_id, student_id) VALUES (2, 1, 99); "
                + "DELETE FROM \"school.student\" WHERE tenant_id = 1 AND id = 7"
        );

        await Assert
            .That(await sq.RowsAsync("SELECT count(*) FROM \"school.booking\""))
            .IsEquivalentTo(["2"]);
    }

    [Test]
    public async Task Create_changes_the_target_of_a_key_over_existing_rows_on_PostgreSql_and_Sqlite()
    {
        const string Entities =
            "entity Alpha { id: Int @primary; } "
            + "entity Beta { id: Int @primary; code: Int @unique; } ";

        var toAlpha =
            Entities
            + "@foreign_key(ref_id) -> Alpha entity Link { id: Int @primary; ref_id: Int; }";

        var toBeta =
            Entities
            + "@foreign_key(ref_id) -> Beta entity Link { id: Int @primary; ref_id: Int; }";

        var toBetaCode =
            Entities
            + "@foreign_key(ref_id) -> Beta(code) entity Link { id: Int @primary; ref_id: Int; }";

        var first = Authored(SchemaState.Empty, toAlpha);
        var switchEntity = Authored(Replayed(first), toBeta);
        var switchColumn = Authored(Replayed(first, switchEntity), toBetaCode);

        await Assert.That(switchEntity).Contains("remove @foreign_key(ref_id) -> Alpha;");
        await Assert.That(switchEntity).Contains("add @foreign_key(ref_id) -> Beta;");
        await Assert.That(switchColumn).Contains("remove @foreign_key(ref_id) -> Beta;");
        await Assert.That(switchColumn).Contains("add @foreign_key(ref_id) -> Beta(code);");

        // PostgreSQL: valid rows succeed through both target changes, orphan row fails with ORM244.
        await using var pg = await AppliedDatabase.CreateAsync();
        await ApplyAsync(pg, first);

        await pg.ExecuteAsync(
            "INSERT INTO school.alpha (id) VALUES (10); "
                + "INSERT INTO school.beta (id, code) VALUES (10, 10); "
                + "INSERT INTO school.link (id, ref_id) VALUES (1, 10)"
        );

        await ApplyAsync(pg, first, switchEntity);

        await Assert
            .That(
                await pg.RowsAsync(
                    "SELECT pg_get_constraintdef(oid) FROM pg_constraint "
                        + "WHERE conrelid = 'school.link'::regclass AND contype = 'f'"
                )
            )
            .IsEquivalentTo(["FOREIGN KEY (ref_id) REFERENCES school.beta(id)"]);

        await ApplyAsync(pg, first, switchEntity, switchColumn);

        await Assert
            .That(
                await pg.RowsAsync(
                    "SELECT pg_get_constraintdef(oid) FROM pg_constraint "
                        + "WHERE conrelid = 'school.link'::regclass AND contype = 'f'"
                )
            )
            .IsEquivalentTo(["FOREIGN KEY (ref_id) REFERENCES school.beta(code)"]);

        await using var pgOrphan = await AppliedDatabase.CreateAsync();
        await ApplyAsync(pgOrphan, first);

        await pgOrphan.ExecuteAsync(
            "INSERT INTO school.alpha (id) VALUES (10); "
                + "INSERT INTO school.beta (id, code) VALUES (20, 200); "
                + "INSERT INTO school.link (id, ref_id) VALUES (1, 10)"
        );

        var pgRefused = await new MigrationApplier(pgOrphan.DataSource, "1").ApplyAsync(
            Directory(first, switchEntity),
            allowDestructive: true
        );

        await Assert.That(pgRefused.Refusal?.Code).IsEqualTo("ORM244");
        await Assert.That(pgRefused.Refusal?.Message).Contains("LEFT JOIN");

        // SQLite: valid rows succeed through both target changes, orphan row fails with ORM244.
        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(first);

        await sq.ExecuteAsync(
            "INSERT INTO \"school.alpha\" (id) VALUES (10); "
                + "INSERT INTO \"school.beta\" (id, code) VALUES (10, 10); "
                + "INSERT INTO \"school.link\" (id, ref_id) VALUES (1, 10)"
        );

        await sq.AppliesAsync(first, switchEntity);
        await Assert.That(await sq.DifferenceAsync(first, switchEntity)).IsEmpty();

        await sq.AppliesAsync(first, switchEntity, switchColumn);
        await Assert.That(await sq.DifferenceAsync(first, switchEntity, switchColumn)).IsEmpty();

        await Assert
            .That(await sq.RowsAsync("SELECT ref_id FROM \"school.link\""))
            .IsEquivalentTo(["10"]);

        await using var sqOrphan = SqliteAppliedDatabase.Create();
        await sqOrphan.AppliesAsync(first);

        await sqOrphan.ExecuteAsync(
            "INSERT INTO \"school.alpha\" (id) VALUES (10); "
                + "INSERT INTO \"school.beta\" (id, code) VALUES (20, 200); "
                + "INSERT INTO \"school.link\" (id, ref_id) VALUES (1, 10)"
        );

        var sqRefused = await sqOrphan.ApplyAsync(first, switchEntity);

        await Assert.That(sqRefused.Refusal?.Code).IsEqualTo("ORM244");
        await Assert.That(sqRefused.Refusal?.Message).Contains("LEFT JOIN");
    }

    [Test]
    public async Task A_pinned_name_is_given_and_changed()
    {
        var first = Authored(SchemaState.Empty, Booking(Student));

        var named = Authored(
            Replayed(first),
            Booking(
                "@foreign_key(tenant_id, student_id, name: \"of_a_student\") -> Student(tenant_id, id)"
            )
        );

        await using var database = await AppliesAsync(first, named);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT conname FROM pg_constraint WHERE contype = 'f' AND conrelid = 'school.booking'::regclass"
                )
            )
            .IsEquivalentTo(["of_a_student"]);
    }

    [Test]
    public async Task Renames_of_both_sides_keep_the_key_under_its_derived_name()
    {
        var first = Authored(SchemaState.Empty, Booking(Student));

        await using var database = await AppliesAsync(
            first,
            "module school; alter entity Booking { rename student_id to pupil_id; }",
            "module school; alter entity Student { rename id to number; }",
            "module school; rename entity Student to Pupil; rename entity Booking to Visit;"
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT conname || ': ' || pg_get_constraintdef(oid) FROM pg_constraint "
                        + "WHERE contype = 'f' AND conrelid = 'school.visit'::regclass"
                )
            )
            .IsEquivalentTo([
                "visit_tenant_id_pupil_id_fkey: "
                    + "FOREIGN KEY (tenant_id, pupil_id) REFERENCES school.pupil(tenant_id, number)",
            ]);
    }

    [Test]
    public async Task Two_keys_over_one_column_each_stay_themselves_through_rename_add_and_partial_removal()
    {
        const string Base =
            "entity Room { id: Int @primary; code: Int @unique; } "
            + "entity Stay { id: Int @primary; }";

        const string Twice =
            "entity Room { id: Int @primary; code: Int @unique; } "
            + "@foreign_key(room, name: \"of_the_code\", on_delete: \"cascade\") -> Room(code) "
            + "@foreign_key(room) -> Room entity Stay { id: Int @primary; room: Int?; }";

        const string OnlyId =
            "entity Room { id: Int @primary; code: Int @unique; } "
            + "@foreign_key(hall) -> Room entity Stay { id: Int @primary; hall: Int?; }";

        const string Renaming = "module school; alter entity Stay { rename room to hall; }";

        // Adding a new column with two foreign keys at once must rebuild on SQLite.
        var initial = Authored(SchemaState.Empty, Base);
        var addTwo = Authored(Replayed(initial), Twice);
        var dropOne = Authored(Replayed(initial, addTwo, Renaming), OnlyId);

        await using var pg = await AppliesAsync(initial, addTwo, Renaming);

        await Assert
            .That(
                await pg.RowsAsync(
                    "SELECT conname || ': ' || pg_get_constraintdef(oid) FROM pg_constraint "
                        + "WHERE contype = 'f' AND conrelid = 'school.stay'::regclass ORDER BY 1"
                )
            )
            .IsEquivalentTo([
                "of_the_code: FOREIGN KEY (hall) REFERENCES school.room(code) ON DELETE CASCADE",
                "stay_hall_fkey: FOREIGN KEY (hall) REFERENCES school.room(id)",
            ]);

        await ApplyAsync(pg, initial, addTwo, Renaming, dropOne);

        await Assert
            .That(
                await pg.RowsAsync(
                    "SELECT conname || ': ' || pg_get_constraintdef(oid) FROM pg_constraint "
                        + "WHERE contype = 'f' AND conrelid = 'school.stay'::regclass ORDER BY 1"
                )
            )
            .IsEquivalentTo(["stay_hall_fkey: FOREIGN KEY (hall) REFERENCES school.room(id)"]);

        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(initial);

        await sq.ExecuteAsync(
            "INSERT INTO \"school.room\" (id, code) VALUES (1, 1); INSERT INTO \"school.stay\" (id) VALUES (10)"
        );

        await sq.AppliesAsync(initial, addTwo);
        await Assert.That(await sq.DifferenceAsync(initial, addTwo)).IsEmpty();

        await sq.AppliesAsync(initial, addTwo, Renaming);
        await Assert.That(await sq.DifferenceAsync(initial, addTwo, Renaming)).IsEmpty();

        await sq.AppliesAsync(initial, addTwo, Renaming, dropOne);
        await Assert.That(await sq.DifferenceAsync(initial, addTwo, Renaming, dropOne)).IsEmpty();
    }

    [Test]
    public async Task A_kept_column_holds_its_key_until_it_is_dropped()
    {
        const string Keyed =
            "entity Seat { id: Int @primary; } @foreign_key(seat_id) -> Seat entity Ticket { id: Int @primary; seat_id: Int?; }";

        const string Held =
            "SELECT conname FROM pg_constraint WHERE contype = 'f' AND conrelid = 'school.ticket'::regclass";

        var first = Authored(SchemaState.Empty, Keyed);

        var kept = Authored(
            Replayed(first),
            "entity Seat { id: Int @primary; } entity Ticket { id: Int @primary; }"
        );

        await Assert.That(kept).Contains("keep seat_id;");
        await Assert.That(kept).DoesNotContain("remove @foreign_key");

        // Not compared with a database of the schema, which has nothing of what is kept.
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, first, kept);
        await Assert.That(await database.RowsAsync(Held)).IsEquivalentTo(["ticket_seat_id_fkey"]);

        var back = Authored(Replayed(first, kept), Keyed);

        await Assert.That(back).DoesNotContain("add @foreign_key");

        await ApplyAsync(database, first, kept, back);
        await Assert.That(await database.RowsAsync(Held)).IsEquivalentTo(["ticket_seat_id_fkey"]);
        await Assert.That(Authored(Replayed(first, kept, back), Keyed)).IsEmpty();

        await using var dropped = await AppliedDatabase.CreateAsync();

        await ApplyAsync(
            dropped,
            first,
            kept,
            "module school; alter entity Ticket { drop seat_id; }"
        );

        await Assert.That(await dropped.RowsAsync(Held)).IsEmpty();

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(first, kept);

        await Assert
            .That(await sqlite.TableSqlAsync("school.ticket"))
            .Contains("ticket_seat_id_fkey");

        await sqlite.AppliesAsync(first, kept, back);
        await Assert.That(await sqlite.DifferenceAsync(first, kept, back)).IsEmpty();
    }

    [Test]
    public async Task Create_removes_a_held_key_when_the_column_returns_after_its_target_was_kept()
    {
        const string Keyed =
            "entity Seat { id: Int @primary; } @foreign_key(seat_id) -> Seat entity Ticket { id: Int @primary; seat_id: Int?; }";

        var first = Authored(SchemaState.Empty, Keyed);

        var keptColumn = Authored(
            Replayed(first),
            "entity Seat { id: Int @primary; } entity Ticket { id: Int @primary; }"
        );

        var keptTarget = Authored(
            Replayed(first, keptColumn),
            "entity Ticket { id: Int @primary; }"
        );

        var restoredWithoutKey = Authored(
            Replayed(first, keptColumn, keptTarget),
            "entity Ticket { id: Int @primary; seat_id: Int?; }"
        );

        await Assert.That(restoredWithoutKey).Contains("restore seat_id: Int?;");

        await Assert
            .That(restoredWithoutKey)
            .Contains("remove constraint \"ticket_seat_id_fkey\";");

        await using var pg = await AppliedDatabase.CreateAsync();
        await ApplyAsync(pg, first, keptColumn, keptTarget, restoredWithoutKey);

        await Assert
            .That(
                await pg.RowsAsync(
                    "SELECT conname FROM pg_constraint WHERE contype = 'f' AND conrelid = 'school.ticket'::regclass"
                )
            )
            .IsEmpty();

        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(first, keptColumn, keptTarget, restoredWithoutKey);

        await Assert
            .That(await sq.TableSqlAsync("school.ticket"))
            .DoesNotContain("ticket_seat_id_fkey");
    }

    [Test]
    public async Task Create_removes_a_held_key_under_the_new_table_name_when_retabled_and_restored()
    {
        const string Keyed =
            "entity Seat { id: Int @primary; } @foreign_key(seat_id) -> Seat entity Ticket { id: Int @primary; seat_id: Int?; }";

        const string Retabled =
            "entity Seat { id: Int @primary; } @table(\"tickets\") entity Ticket { id: Int @primary; seat_id: Int?; }";

        var first = Authored(SchemaState.Empty, Keyed);

        var keptColumn = Authored(
            Replayed(first),
            "entity Seat { id: Int @primary; } entity Ticket { id: Int @primary; }"
        );

        var retabledAndRestored = Authored(Replayed(first, keptColumn), Retabled);

        await Assert
            .That(retabledAndRestored)
            .Contains("remove constraint \"tickets_seat_id_fkey\";");

        await Assert
            .That(Authored(Replayed(first, keptColumn, retabledAndRestored), Retabled))
            .IsEmpty();

        await using var pg = await AppliedDatabase.CreateAsync();
        await ApplyAsync(pg, first, keptColumn, retabledAndRestored);

        await Assert
            .That(
                await pg.RowsAsync(
                    "SELECT conname FROM pg_constraint WHERE contype = 'f' AND conrelid = 'school.tickets'::regclass"
                )
            )
            .IsEmpty();

        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(first, keptColumn, retabledAndRestored);

        await Assert.That(await sq.TableSqlAsync("tickets")).DoesNotContain("tickets_seat_id_fkey");
    }

    [Test]
    public async Task Renaming_and_retyping_a_declared_key_column_in_one_migration_succeeds_on_PostgreSql()
    {
        const string Initial =
            "entity Seat { id: Int @primary; } "
            + "@foreign_key(seat_id) -> Seat entity Ticket { id: Int @primary; seat_id: Int; }";

        var first = Authored(SchemaState.Empty, Initial);

        const string RenameAndRetype =
            "module school; "
            + "alter entity Seat { alter id: Long @primary; } "
            + "alter entity Ticket { rename seat_id to chair_id; alter chair_id: Long; }";

        await using var pg = await AppliesAsync(first, RenameAndRetype);

        await Assert
            .That(
                await pg.RowsAsync(
                    "SELECT conname || ': ' || pg_get_constraintdef(oid) FROM pg_constraint "
                        + "WHERE contype = 'f' AND conrelid = 'school.ticket'::regclass"
                )
            )
            .IsEquivalentTo([
                "ticket_chair_id_fkey: FOREIGN KEY (chair_id) REFERENCES school.seat(id)",
            ]);
    }

    [Test]
    public async Task Create_removes_a_composite_key_in_declare_when_a_primary_key_member_is_kept()
    {
        const string Before =
            "@primary(tenant_id, id) entity Student { tenant_id: Int; id: Int; } "
            + "@primary(tenant_id, code) @foreign_key(tenant_id, student_id) -> Student(tenant_id, id) "
            + "entity Booking { tenant_id: Int; code: Int; student_id: Int; }";

        const string After =
            "@primary(tenant_id, id) entity Student { tenant_id: Int; id: Int; } "
            + "entity Booking { id: Int @primary; student_id: Int; }";

        var first = Authored(SchemaState.Empty, Before);
        var changed = Authored(Replayed(first), After);

        await Assert.That(changed).Contains("declare {");

        await Assert
            .That(
                changed.IndexOf(
                    "remove @foreign_key(tenant_id, student_id) -> Student(tenant_id, id);",
                    StringComparison.Ordinal
                )
            )
            .IsLessThan(changed.IndexOf("keep tenant_id;", StringComparison.Ordinal));

        var replayed = MigrationReplay.Run(
            [
                MigrationParser.Parse("migrations/0001_a.goml", first),
                MigrationParser.Parse("migrations/0002_b.goml", changed),
            ],
            NamingConvention.SnakeCase
        );

        await Assert.That(replayed.Diagnostics.Where(x => x.Descriptor.Id != "ORM237")).IsEmpty();
        await Assert.That(Authored(replayed.Final, After)).IsEmpty();
    }

    [Test]
    public async Task Two_entities_that_refer_to_each_other_are_created()
    {
        const string Cycle =
            "@foreign_key(peer_id) -> Right entity Left { id: Int @primary; peer_id: Int?; } "
            + "@foreign_key(peer_id) -> Left entity Right { id: Int @primary; peer_id: Int?; }";

        var first = Authored(SchemaState.Empty, Cycle);

        await using var database = await AppliesAsync(first);
        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(first);

        await Assert.That(await sqlite.DifferenceAsync(first)).IsEmpty();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT count(*) FROM pg_constraint WHERE contype = 'f' AND connamespace = 'school'::regnamespace"
                )
            )
            .IsEquivalentTo(["2"]);
    }

    [Test]
    public async Task Rows_that_refer_to_nothing_stop_the_migration_with_the_query_that_lists_them()
    {
        var first = Authored(SchemaState.Empty, Bare);
        var added = Authored(Replayed(first), Booking(Student));
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, first);

        await database.ExecuteAsync(
            "INSERT INTO school.student (tenant_id, id) VALUES (1, 7); "
                + "INSERT INTO school.booking (id, tenant_id, student_id) VALUES (1, 2, 7)"
        );

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(first, added),
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM244");
        await Assert.That(report.Refusal?.Message).Contains("LEFT JOIN");

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(first);

        await sqlite.ExecuteAsync(
            "INSERT INTO \"school.student\" (tenant_id, id) VALUES (1, 7); "
                + "INSERT INTO \"school.booking\" (id, tenant_id, student_id) VALUES (1, 2, 7)"
        );

        var refused = await sqlite.ApplyAsync(first, added);

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM244");
        await Assert.That(refused.Refusal?.Message).Contains("LEFT JOIN");
    }

    [Test]
    public async Task SQLite_rebuilds_the_table_and_keeps_the_rows_of_a_cascade()
    {
        const string Cascading =
            "@foreign_key(tenant_id, student_id, on_delete: \"cascade\") -> Student";

        var first = Authored(SchemaState.Empty, Bare);
        var added = Authored(Replayed(first), Booking(Cascading));

        var widened = Authored(
            Replayed(first, added),
            "@primary(tenant_id, id) entity Student { tenant_id: Int; id: Int; name: String?; } "
                + "@unique(tenant_id, code) entity Room { id: Int @primary; tenant_id: Int; code: Int; } "
                + Cascading
                + " entity Booking { id: Int @primary; tenant_id: Int; student_id: Int; code: Long?; }"
        );

        var removed = Authored(Replayed(first, added), Bare);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(first);

        await sqlite.ExecuteAsync(
            "INSERT INTO \"school.student\" (tenant_id, id) VALUES (1, 7), (2, 7); "
                + "INSERT INTO \"school.booking\" (id, tenant_id, student_id) VALUES (1, 1, 7), (2, 2, 7)"
        );

        await sqlite.AppliesAsync(first, added);
        await Assert.That(await sqlite.DifferenceAsync(first, added)).IsEmpty();

        await sqlite.AppliesAsync(first, added, widened);
        await Assert.That(await sqlite.DifferenceAsync(first, added, widened)).IsEmpty();

        await Assert
            .That(await sqlite.RowsAsync("SELECT count(*) FROM \"school.booking\""))
            .IsEquivalentTo(["2"]);

        await sqlite.ExecuteAsync(
            "PRAGMA foreign_keys = ON; DELETE FROM \"school.student\" WHERE tenant_id = 1"
        );

        await Assert
            .That(await sqlite.RowsAsync("SELECT tenant_id FROM \"school.booking\""))
            .IsEquivalentTo(["2"]);

        await using var other = SqliteAppliedDatabase.Create();
        await other.AppliesAsync(first, added, removed);
        await Assert.That(await other.DifferenceAsync(first, added, removed)).IsEmpty();
    }

    [Test]
    public async Task A_key_onto_an_external_entity_is_migrated_and_enforced_on_PostgreSql_and_Sqlite()
    {
        const string Schema =
            "external entity Legacy { id: Int @primary; code: Int @unique; } "
            + "@foreign_key(legacy_code, on_delete: \"restrict\") -> Legacy(code) "
            + "entity Link { id: Int @primary; legacy_code: Int; }";

        var first = Authored(SchemaState.Empty, Schema);

        await Assert.That(first).Contains("external entity Legacy");

        await Assert
            .That(first)
            .Contains("@foreign_key(legacy_code, on_delete: \"restrict\") -> Legacy(code)");

        // PostgreSQL: pre-existing external table + apply + enforcement + status UpToDate.
        await using var pg = await AppliedDatabase.CreateAsync();

        await pg.ExecuteAsync(
            "CREATE SCHEMA school; "
                + "CREATE TABLE school.legacy (id integer PRIMARY KEY, code integer NOT NULL UNIQUE); "
                + "INSERT INTO school.legacy (id, code) VALUES (1, 100)"
        );

        await ApplyAsync(pg, first);

        await pg.ExecuteAsync("INSERT INTO school.link (id, legacy_code) VALUES (1, 100)");

        await Assert
            .That(async () =>
                await pg.ExecuteAsync("INSERT INTO school.link (id, legacy_code) VALUES (2, 999)")
            )
            .Throws<DbException>();

        await Assert
            .That(async () => await pg.ExecuteAsync("DELETE FROM school.legacy WHERE id = 1"))
            .Throws<DbException>();

        var pgStatus = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            first
        );

        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(pgStatus.Divergences).IsEmpty();
        await Assert.That(pgStatus.Warnings).IsEmpty();

        // SQLite: pre-existing external table + apply + enforcement + status UpToDate.
        await using var sq = SqliteAppliedDatabase.Create();

        await sq.ExecuteAsync(
            "CREATE TABLE \"school.legacy\" (id INTEGER NOT NULL PRIMARY KEY, code INTEGER NOT NULL UNIQUE); "
                + "INSERT INTO \"school.legacy\" (id, code) VALUES (1, 100)"
        );

        await sq.AppliesAsync(first);

        await sq.ExecuteAsync(
            "PRAGMA foreign_keys = ON; INSERT INTO \"school.link\" (id, legacy_code) VALUES (1, 100)"
        );

        await Assert
            .That(async () =>
                await sq.ExecuteAsync(
                    "PRAGMA foreign_keys = ON; INSERT INTO \"school.link\" (id, legacy_code) VALUES (2, 999)"
                )
            )
            .Throws<DbException>();

        await Assert
            .That(async () =>
                await sq.ExecuteAsync(
                    "PRAGMA foreign_keys = ON; DELETE FROM \"school.legacy\" WHERE id = 1"
                )
            )
            .Throws<DbException>();

        var sqStatus = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            first
        );

        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(sqStatus.Divergences).IsEmpty();
        await Assert.That(sqStatus.Warnings).IsEmpty();
    }

    [Test]
    public async Task Status_and_baseline_review_declared_foreign_key_delete_rules_on_PostgreSql_and_Sqlite()
    {
        var schema = Booking(
            "@foreign_key(tenant_id, student_id, on_delete: \"restrict\") -> Student(tenant_id, id) "
                + "@foreign_key(tenant_id, code) -> Room(tenant_id, code)"
        );

        var first = Authored(SchemaState.Empty, schema);

        // PostgreSQL: matching -> UpToDate; altered rule -> ORM598 Diverged; undeclared DB rule -> warning only.
        await using var pg = await AppliedDatabase.CreateAsync();
        await ApplyAsync(pg, first);

        var pgClean = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            first
        );

        await Assert.That(pgClean.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(pgClean.Divergences).IsEmpty();
        await Assert.That(pgClean.Warnings).IsEmpty();

        // Drift the declared RESTRICT key to CASCADE, and add an undeclared CASCADE on the plain key.
        await pg.ExecuteAsync(
            """
            ALTER TABLE school.booking DROP CONSTRAINT booking_tenant_id_student_id_fkey;
            ALTER TABLE school.booking ADD CONSTRAINT booking_tenant_id_student_id_fkey
                FOREIGN KEY (tenant_id, student_id) REFERENCES school.student (tenant_id, id) ON DELETE CASCADE;
            ALTER TABLE school.booking DROP CONSTRAINT booking_tenant_id_code_fkey;
            ALTER TABLE school.booking ADD CONSTRAINT booking_tenant_id_code_fkey
                FOREIGN KEY (tenant_id, code) REFERENCES school.room (tenant_id, code) ON DELETE CASCADE;
            """
        );

        var pgDrifted = await ReadStatusAsync(
            PostgreSqlMigrationDatabase.Instance,
            pg.DataSource,
            first
        );

        await Assert.That(pgDrifted.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(pgDrifted.Divergences.Select(x => x.Code)).Contains("ORM598");

        await Assert
            .That(string.Join('\n', pgDrifted.Divergences.Select(x => x.Message)))
            .Contains("ON DELETE RESTRICT");

        await Assert
            .That(string.Join('\n', pgDrifted.Warnings))
            .Contains("which the schema does not declare");

        // SQLite: matching -> UpToDate; altered rule -> ORM598 Diverged.
        await using var sq = SqliteAppliedDatabase.Create();
        await sq.AppliesAsync(first);

        var sqClean = await ReadStatusAsync(SqliteMigrationDatabase.Instance, sq.DataSource, first);

        await Assert.That(sqClean.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(sqClean.Divergences).IsEmpty();
        await Assert.That(sqClean.Warnings).IsEmpty();

        await sq.RewriteAsync(
            "school.booking",
            x => x.Replace("ON DELETE RESTRICT", "ON DELETE CASCADE", StringComparison.Ordinal)
        );

        var sqDrifted = await ReadStatusAsync(
            SqliteMigrationDatabase.Instance,
            sq.DataSource,
            first
        );

        await Assert.That(sqDrifted.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(sqDrifted.Divergences.Select(x => x.Code)).Contains("ORM598");

        await Assert
            .That(string.Join('\n', sqDrifted.Divergences.Select(x => x.Message)))
            .Contains("ON DELETE RESTRICT");
    }

    [Test]
    public async Task Create_keeps_referring_entity_before_its_target()
    {
        var first = Authored(
            SchemaState.Empty,
            "entity Target { id: Int @primary; } "
                + "@foreign_key(target_id) -> Target entity Holder { id: Int @primary; target_id: Int; }"
        );

        var keptBoth = Authored(Replayed(first), "entity Other { id: Int @primary; }");

        await Assert
            .That(keptBoth.IndexOf("keep entity Holder;", StringComparison.Ordinal))
            .IsLessThan(keptBoth.IndexOf("keep entity Target;", StringComparison.Ordinal));

        await using var pg = await AppliedDatabase.CreateAsync();
        await ApplyAsync(pg, first, keptBoth);
    }

    [Test]
    public async Task A_baseline_lists_a_key_that_the_database_lacks()
    {
        var first = Authored(SchemaState.Empty, Booking(Student));
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA school; "
                + "CREATE TABLE school.student (tenant_id integer, id integer, CONSTRAINT student_pkey PRIMARY KEY (tenant_id, id)); "
                + "CREATE TABLE school.room (id integer CONSTRAINT room_pkey PRIMARY KEY, tenant_id integer NOT NULL, "
                + "code integer NOT NULL, CONSTRAINT room_tenant_id_code_key UNIQUE (tenant_id, code)); "
                + "CREATE TABLE school.booking (id integer CONSTRAINT booking_pkey PRIMARY KEY, "
                + "tenant_id integer NOT NULL, student_id integer NOT NULL, code integer)"
        );

        var report = await new MigrationRecorder(
            Directory(("base", first)),
            database.DataSource,
            "1"
        ).BaselineAsync();

        await Assert
            .That(string.Join('\n', report.Notes) + report.Refusal?.Message)
            .Contains("booking_tenant_id_student_id_fkey");
    }

    private static string Booking(string keys) =>
        Targets + keys + " entity Booking { " + Members + "}";

    private static async Task<MigrationStatus> ReadStatusAsync(
        IMigrationDatabase database,
        Abstractions.Providers.IDataSource dataSource,
        params string[] texts
    )
    {
        var reading = ReadableDirectory.From(LanguageMigrations.Files(texts));
        var reader = new MigrationStatusReader(reading.Directory!, database);

        return await reader.ReadAsync(dataSource, project: null);
    }

    private static SchemaState Replayed(params string[] texts) =>
        MigrationReplay
            .Run(
                [
                    .. texts.Select(
                        (x, i) => MigrationParser.Parse($"migrations/{i + 1:0000}_m.goml", x)
                    ),
                ],
                NamingConvention.SnakeCase
            )
            .Final;

    private static string Authored(SchemaState state, string project)
    {
        var declared = DeclaredSchema.Read(
            [new SchemaSource("schema/school.goql", "module school; " + project, "snake_case")],
            NamingConvention.SnakeCase
        );

        return declared.HasErrors
            ? throw new InvalidOperationException(string.Join('\n', declared.Diagnostics))
            : MigrationPlanner
                .Plan(
                    state,
                    SchemaShape.Of(declared.Modules, NamingConvention.SnakeCase),
                    NamingConvention.SnakeCase,
                    declared.Extensions
                )
                .Text;
    }

    private static async Task ApplyAsync(AppliedDatabase database, params string[] texts)
    {
        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(texts),
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    // Applies each file to an empty database, and holds what it then has to the schema.
    private static async Task<AppliedDatabase> AppliesAsync(params string[] texts)
    {
        var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, texts);

        var final = Directory(texts).InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, database.ConnectionString))
            .IsEqualTo(string.Empty);

        return database;
    }
}
