using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 086: a member becomes a relation over the same column, and a member again, on both databases, through
/// <c>apply</c> and through the script. The rows stay, and the database is the one that the schema makes at once.
/// </summary>
public sealed class MemberConversionConformanceTests
{
    private const string Room = """
        create module app
        create entity Room {
          id: Int @primary; tenant_id: Int; code: String
          rules { unique(tenant_id, code) }
        }

        """;

    private const string RoomOfItsKey = """
        create module app
        create entity Room {
          id: Int; tenant_id: Int; code: String
          rules { primary(tenant_id, code) }
        }

        """;

    private const string Change =
        "module app; alter entity Booking { rename room_code to room; alter room: Room by (tenant_id shared, code) }";

    private const string WayBack =
        "module app; alter entity Booking { rename room to room_code; alter room_code: String }";

    private const string Line =
        "create entity Line { id: Int @primary; booking: Booking by (tenant_id, room_code) }";

    // An index, a unique, a check and what refers to the table are there when it is built again.
    private const string Ruled =
        "create entity Booking { id: Int @primary; tenant_id: Int; room_code: String; day: Int; "
        + "rules { unique(tenant_id, room_code); index(room_code, day); check(room_code != \"x\") } }\n"
        + Line;

    private const string Keyed =
        "create entity Booking { tenant_id: Int; room_code: String; day: Int; id: Int @unique; "
        + "rules { primary(tenant_id, room_code) } }\n"
        + Line;

    private const string Rooms =
        "INSERT INTO [app.room] (id, tenant_id, code) VALUES (1, 1, 'A1'), (2, 2, 'B2');";

    private const string Rows =
        Rooms
        + "INSERT INTO [app.booking] (id, tenant_id, room_code, day) VALUES (10, 1, 'A1', 5), (11, 2, 'B2', 6);"
        + "INSERT INTO [app.line] (id, booking_tenant_id, booking_room_code) VALUES (100, 1, 'A1'), (101, 2, 'B2');";

    private const string Bookings =
        "SELECT id, tenant_id, room_code, day FROM [app.booking] ORDER BY id";

    private const string Orphan =
        "INSERT INTO [app.booking] (id, tenant_id, room_code, day) VALUES (12, 1, 'B2', 7);";

    // The names are those that the rule had while the member was a relation.
    [Test]
    [Arguments(
        "unique(owner.id, day)",
        "remove unique(owner.id, day); add unique(owner, day)",
        false
    )]
    [Arguments("unique(owner.id, day)", "remove unique(owner.id, day)", true)]
    [Arguments("unique(owner.id, day)", "remove constraint \"booking_owner.id_day_key\"", false)]
    [Arguments("index(owner.id, day)", "remove index(name: \"booking_owner_id_day_idx\")", false)]
    [Arguments("index(owner.id, day)", "remove index(name: \"booking_owner_id_day_idx\")", true)]
    public async Task A_rule_is_removed_by_the_name_that_it_had(
        string rule,
        string removal,
        bool isScript
    )
    {
        var steps = new[]
        {
            "create module app; create entity User { id: Int @primary }; "
                + $"create entity Booking {{ id: Int @primary; day: Int; owner: User; rules {{ {rule} }} }}",
            $"module app; alter entity Booking {{ alter owner: Int; {removal} }}",
        };

        foreach (var database in await DatabasesAsync(isScript))
        {
            await using var _ = database;

            await database.MigratesAsync(steps[..1]);
            await database.MigratesAsync(steps);

            await Assert.That(await database.DifferenceAsync(steps)).IsEmpty();
        }
    }

    // The part that 'by (…)' names comes in a statement after the one that creates its entity.
    [Test]
    [Arguments("", "add code: String; add unique(tenant_id, code)", false)]
    [Arguments("", "add code: String; add unique(tenant_id, code)", true)]
    [Arguments("; code: String?", "alter code: String; add unique(tenant_id, code)", false)]
    [Arguments("; code: String?", "alter code: String; add unique(tenant_id, code)", true)]
    public async Task A_value_becomes_a_relation_to_an_entity_whose_part_comes_later(
        string created,
        string added,
        bool isScript
    )
    {
        var steps = new[]
        {
            "create module app; create entity Booking { id: Int @primary; tenant_id: Int; room: String }",
            "module app; alter entity Booking { alter room: Hall by (tenant_id shared, code) }; "
                + $"create entity Hall {{ id: Int @primary; tenant_id: Int{created} }}; alter entity Hall {{ {added} }}",
        };

        foreach (var database in await DatabasesAsync(isScript))
        {
            await using var _ = database;

            await database.MigratesAsync(steps[..1]);
            await database.MigratesAsync(steps);

            await Assert.That(await database.DifferenceAsync(steps)).IsEmpty();
        }
    }

    // Both columns are 'text', so that the smaller size asks nothing of the column. No row can refer to the new entity yet.
    [Test]
    [Arguments("String(20)? @postgres::column_type(\"text\")", false)]
    [Arguments("String(20)? @postgres::column_type(\"text\")", true)]
    [Arguments("String?", false)]
    [Arguments("String?", true)]
    public async Task A_value_becomes_a_relation_to_a_later_entity_of_a_smaller_size(
        string value,
        bool isScript
    )
    {
        var steps = new[]
        {
            $"create module app; create entity Booking {{ id: Int @primary; room: {value} }}",
            "module app; alter entity Booking { alter room: Hall? }; "
                + "create entity Hall { code: String(5) @primary @postgres::column_type(\"text\") }",
        };

        foreach (var database in await DatabasesAsync(isScript))
        {
            await using var _ = database;

            await database.MigratesAsync(steps[..1]);

            await database.ExecuteAsync("INSERT INTO [app.booking] (id, room) VALUES (10, NULL);");

            await database.MigratesAsync(steps);

            await Assert.That(await database.DifferenceAsync(steps)).IsEmpty();

            await Assert
                .That(await database.RowsAsync("SELECT id FROM [app.booking]"))
                .IsEquivalentTo(["10"]);
        }
    }

    // A second 'alter' says the size of the value before the entity comes, over the same column.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_later_alter_gives_a_smaller_size_before_the_entity_comes(bool isScript)
    {
        var steps = new[]
        {
            "create module app; create entity Booking { id: Int @primary; "
                + "room: String(20)? @postgres::column_type(\"text\") }",
            "module app; alter entity Booking { alter room: Hall? }; "
                + "alter entity Booking { alter room: String(5)? @postgres::column_type(\"text\") }; "
                + "create entity Hall { code: String(5) @primary @postgres::column_type(\"text\") }",
        };

        foreach (var database in await DatabasesAsync(isScript))
        {
            await using var _ = database;

            await database.MigratesAsync(steps[..1]);
            await database.ExecuteAsync("INSERT INTO [app.booking] (id, room) VALUES (10, 'A1');");
            await database.MigratesAsync(steps);

            await Assert.That(await database.DifferenceAsync(steps)).IsEmpty();

            await Assert
                .That(await database.RowsAsync("SELECT id, room FROM [app.booking]"))
                .IsEquivalentTo(["10|A1"]);
        }
    }

    // The 'run' takes 'c' out of the key of a desk and drops the column of the booking; the index is removed by the name
    // that it had while the owner was a relation.
    [Test]
    public async Task An_index_is_removed_by_its_former_name_once_its_part_left_the_key()
    {
        const string before =
            "create module app; create entity Room { id: Int @primary }; "
            + "create entity Desk { a: Int; b: Int; rules { primary(a, b) } }; "
            + "create entity Booking { id: Int @primary; owner: Room; desk: Desk; rules { index(owner.id, desk.a) } }";

        const string change = """
            module app; alter entity Booking { alter owner: Int }; alter entity Desk { rename a to c }
            declare { alter entity Desk { remove primary(c, b); add primary(b) } } run {
              postgres::sql {
                ALTER TABLE app.booking DROP CONSTRAINT booking_desk_c_desk_b_fkey;
                ALTER TABLE app.booking DROP COLUMN desk_c;
                ALTER TABLE app.desk DROP CONSTRAINT desk_pkey, ADD CONSTRAINT desk_pkey PRIMARY KEY (b);
                ALTER TABLE app.booking RENAME COLUMN desk_b TO desk_id;
                ALTER TABLE app.booking ADD CONSTRAINT booking_desk_id_fkey FOREIGN KEY (desk_id) REFERENCES app.desk (b);
              }
              sqlite::sql {
                CREATE TABLE kept AS SELECT id, owner, desk_b FROM "app.booking";
                DROP TABLE "app.booking";
                CREATE TABLE desks (c INTEGER NOT NULL, b INTEGER NOT NULL, PRIMARY KEY (b));
                DROP TABLE "app.desk";
                ALTER TABLE desks RENAME TO "app.desk";
                CREATE TABLE "app.booking" (id INTEGER NOT NULL, owner INTEGER NOT NULL, desk_id INTEGER NOT NULL,
                  PRIMARY KEY (id), FOREIGN KEY (desk_id) REFERENCES "app.desk" (b));
                INSERT INTO "app.booking" SELECT * FROM kept;
                DROP TABLE kept;
              }
            }
            alter entity Booking { remove index(name: "booking_owner_id_desk_c_idx") }
            """;

        foreach (var database in await DatabasesAsync(isScript: false))
        {
            await using var _ = database;

            await database.MigratesAsync(before);
            await database.MigratesAsync(before, change);

            await Assert.That(await database.DifferenceAsync(before, change)).IsEmpty();
        }
    }

    [Test]
    [Arguments(Room, Ruled, false)]
    [Arguments(Room, Ruled, true)]
    [Arguments(Room, Keyed, false)]
    [Arguments(Room, Keyed, true)]
    [Arguments(RoomOfItsKey, Ruled, false)]
    [Arguments(RoomOfItsKey, Ruled, true)]
    [Arguments(RoomOfItsKey, Keyed, false)]
    [Arguments(RoomOfItsKey, Keyed, true)]
    public async Task The_rows_and_all_that_is_over_them_stay_there_and_back(
        string room,
        string booking,
        bool isScript
    )
    {
        var steps = new[] { room + booking, Change, WayBack };

        foreach (var database in await DatabasesAsync(isScript))
        {
            await using var _ = database;

            await database.MigratesAsync(steps[..1]);
            await database.ExecuteAsync(Rows);

            foreach (var count in new[] { 2, 3 })
            {
                await database.MigratesAsync(steps[..count]);

                await Assert.That(await database.DifferenceAsync(steps[..count])).IsEmpty();

                await Assert
                    .That(await database.RowsAsync(Bookings))
                    .IsEquivalentTo(["10|1|A1|5", "11|2|B2|6"]);

                await Assert
                    .That(await database.RowsAsync("SELECT id FROM [app.line] ORDER BY id"))
                    .IsEquivalentTo(["100", "101"]);
            }

            // Once it is a value again, the row may refer to nothing.
            await database.ExecuteAsync(Orphan);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task The_relation_is_held_to_afterwards(bool isScript)
    {
        foreach (var database in await DatabasesAsync(isScript))
        {
            await using var _ = database;

            await database.MigratesAsync(Room + Ruled);
            await database.ExecuteAsync(Rows);
            await database.MigratesAsync(Room + Ruled, Change);

            await Assert.That(async () => await database.ExecuteAsync(Orphan)).ThrowsException();
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_row_that_refers_to_nothing_fails_the_migration_and_nothing_stays(
        bool isScript
    )
    {
        const string named =
            "create entity Booking { id: Int @primary; tenant_id: Int; place: String; day: Int }";

        const string change =
            "module app; alter entity Booking { add note: String?; rename place to room; "
            + "alter room: Room by (tenant_id shared, code) }";

        foreach (var database in await DatabasesAsync(isScript))
        {
            await using var _ = database;

            await database.MigratesAsync(Room + named);

            await database.ExecuteAsync(
                Rooms + Orphan.Replace("room_code", "place", StringComparison.Ordinal)
            );

            await Assert.That(await database.MigrateAsync(Room + named, change)).IsNotEmpty();
            await Assert.That(await database.DifferenceAsync(Room + named)).IsEmpty();

            await Assert
                .That(await database.RowsAsync("SELECT id, place FROM [app.booking]"))
                .IsEquivalentTo(["12|B2"]);
        }
    }

    [Test]
    [Arguments(Room, false)]
    [Arguments(Room, true)]
    [Arguments(RoomOfItsKey, false)]
    [Arguments(RoomOfItsKey, true)]
    public async Task A_member_that_keeps_its_name_takes_the_column_of_the_relation(
        string room,
        bool isScript
    )
    {
        const string named =
            "create entity Booking { id: Int @primary; tenant_id: Int; room: String?; day: Int; rules { index(room, day) } }";

        const string change =
            "module app; alter entity Booking { alter room: Room? by (tenant_id shared, code) }";

        const string back = "module app; alter entity Booking { alter room: String? }";

        foreach (var database in await DatabasesAsync(isScript))
        {
            await using var _ = database;

            await database.MigratesAsync(room + named);

            await database.ExecuteAsync(
                Rooms
                    + "INSERT INTO [app.booking] (id, tenant_id, room, day) VALUES (10, 1, 'A1', 5), (11, 1, NULL, 6);"
            );

            await database.MigratesAsync(room + named, change);
            await Assert.That(await database.DifferenceAsync(room + named, change)).IsEmpty();

            await Assert
                .That(
                    await database.RowsAsync(
                        "SELECT id, COALESCE(room_code, '-') FROM [app.booking] ORDER BY id"
                    )
                )
                .IsEquivalentTo(["10|A1", "11|-"]);

            await database.MigratesAsync(room + named, change, back);
            await Assert.That(await database.DifferenceAsync(room + named, change, back)).IsEmpty();

            await Assert
                .That(
                    await database.RowsAsync(
                        "SELECT id, COALESCE(room, '-') FROM [app.booking] ORDER BY id"
                    )
                )
                .IsEquivalentTo(["10|A1", "11|-"]);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_view_that_reads_the_member_reads_the_relation(bool isScript)
    {
        const string viewed =
            "create entity Booking { id: Int @primary; tenant_id: Int; room_code: String }\n"
            + "create view Place { from b in Booking select { b.id; b.room_code } }";

        const string change =
            Change
            + "\nalter view Place { from b in Booking select { b.id; room_code = b.room.code } }";

        foreach (var database in await DatabasesAsync(isScript))
        {
            await using var _ = database;

            await database.MigratesAsync(Room + viewed);

            await database.ExecuteAsync(
                Rooms + "INSERT INTO [app.booking] (id, tenant_id, room_code) VALUES (10, 1, 'A1');"
            );

            await database.MigratesAsync(Room + viewed, change);

            await Assert
                .That(await database.RowsAsync("SELECT id, room_code FROM [app.place]"))
                .IsEquivalentTo(["10|A1"]);
        }
    }

    [Test]
    public async Task A_script_for_SQLite_refuses_the_relation_and_writes_the_way_back()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Room + Ruled, Change);

        var forth = ScriptOnSqlite(from: 2, Room + Ruled, Change);
        var back = ScriptOnSqlite(from: 3, Room + Ruled, Change, WayBack);

        // The table has to be built again, which a script cannot do.
        await Assert.That(forth.Refusal!.Code).IsEqualTo("ORM243");
        await Assert.That(await database.RunScriptAsync(back.Script!)).IsEmpty();

        await Assert.That(await database.DifferenceAsync(Room + Ruled, Change, WayBack)).IsEmpty();
    }

    private static ScriptReport ScriptOnSqlite(int from, params string[] texts) =>
        MigrationScript.Write(
            LanguageMigrations.SqliteDirectory(texts).Sequence,
            SqliteAppliedDatabase.ToolVersion,
            from
        );

    // A script on SQLite builds no table again, so that it has a test of its own.
    private static async Task<IReadOnlyList<IConvertedDatabase>> DatabasesAsync(bool isScript) =>
        isScript
            ? [new ConvertedPostgreSql(await AppliedDatabase.CreateAsync(), isScript)]
            :
            [
                new ConvertedPostgreSql(await AppliedDatabase.CreateAsync(), isScript),
                new ConvertedSqlite(SqliteAppliedDatabase.Create()),
            ];

    /// <summary>A database whose tables are written <c>[schema.table]</c>.</summary>
    private interface IConvertedDatabase : IAsyncDisposable
    {
        /// <summary>Runs those of the migrations that did not run yet; what refused them, or nothing.</summary>
        Task<string> MigrateAsync(params string[] texts);

        Task<string> DifferenceAsync(params string[] texts);

        Task ExecuteAsync(string sql);

        Task<List<string>> RowsAsync(string sql);

        async Task MigratesAsync(params string[] texts) =>
            await Assert.That(await MigrateAsync(texts)).IsEmpty();
    }

    // The script starts at the last of the migrations, since those before it ran.
    private static string ScriptOf(PreparedDirectory directory, int count) =>
        MigrationScript
            .Write(
                directory.Sequence,
                AppliedDatabase.ToolVersion,
                from: count,
                allowDestructive: true
            )
            .Script!;

    private sealed class ConvertedPostgreSql(AppliedDatabase database, bool isScript)
        : IConvertedDatabase
    {
        public async Task<string> MigrateAsync(params string[] texts)
        {
            var directory = LanguageMigrations.Directory(texts);

            if (!isScript)
            {
                var report = await new MigrationApplier(
                    database.DataSource,
                    AppliedDatabase.ToolVersion
                ).ApplyAsync(directory, allowDestructive: true);

                return report.Refusal?.Message ?? string.Empty;
            }

            var said = await database.RunWithPsqlAsync(ScriptOf(directory, texts.Length));

            return said.Contains("ERROR", StringComparison.Ordinal) ? said : string.Empty;
        }

        public async Task<string> DifferenceAsync(params string[] texts)
        {
            var final = LanguageMigrations.Directory(texts).Directory.Replayed.Final;
            await using var created = await LanguageMigrations.CreatedAsync(final);

            return await LanguageMigrations.DifferenceAsync(
                created,
                final,
                database.ConnectionString
            );
        }

        public Task ExecuteAsync(string sql) => database.ExecuteAsync(Named(sql));

        public Task<List<string>> RowsAsync(string sql) => database.RowsAsync(Named(sql));

        public ValueTask DisposeAsync() => database.DisposeAsync();

        private static string Named(string sql) => sql.Replace("[", "").Replace("]", "");
    }

    private sealed class ConvertedSqlite(SqliteAppliedDatabase database) : IConvertedDatabase
    {
        public async Task<string> MigrateAsync(params string[] texts) =>
            (await database.ApplyAsync(texts)).Refusal?.Message ?? string.Empty;

        public Task<string> DifferenceAsync(params string[] texts) =>
            database.DifferenceAsync(texts);

        public Task ExecuteAsync(string sql) =>
            database.ExecuteAsync("PRAGMA foreign_keys = ON; " + Named(sql));

        public Task<List<string>> RowsAsync(string sql) => database.RowsAsync(Named(sql));

        public ValueTask DisposeAsync() => database.DisposeAsync();

        private static string Named(string sql) => sql.Replace('[', '"').Replace(']', '"');
    }
}
