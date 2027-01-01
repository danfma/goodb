using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.Migrations.Status;
using Goodb.SourceGeneration.Emit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// #287: what lets go of a reference while a key changes, its own or that of the target, by <c>create</c> and then by
/// <c>apply</c> over rows.
/// </summary>
public sealed class ReferenceOutOfKeyMigrationTests
{
    private const string OneKey = "entity Room { id: Int @primary; b: Int } ";
    private const string TwoKeys = "entity Room { id: Int; b: Int; rules { primary(b, id) } } ";

    private const string InKey =
        "entity Slot { room: Room; id: Int; day: Int; rules { primary(room, day) } } ";

    private const string OutOfKey =
        "entity Slot { id: Int; day: Int; rules { primary(id, day) } } ";

    private const string RoomOfAnother =
        "CREATE SCHEMA m; CREATE TABLE m.room (id int PRIMARY KEY, b int NOT NULL, UNIQUE (b, id)); INSERT INTO m.room VALUES (1, 7);";

    private const string SqliteRoomOfAnother =
        "CREATE TABLE \"m.room\" (id INTEGER PRIMARY KEY NOT NULL, b INTEGER NOT NULL, UNIQUE (b, id)); INSERT INTO \"m.room\" VALUES (1, 7);";

    private const string Slots = "(room_id, id, day) VALUES (1, 5, 3), (1, 6, 4)";

    [Test]
    [Arguments(OneKey, "keep")]
    [Arguments(OneKey, "drop")]
    [Arguments(TwoKeys, "keep")]
    [Arguments(TwoKeys, "drop")]
    public async Task A_reference_leaves_the_key_of_its_entity(string room, string verb)
    {
        await using var story = await Story.BeginAsync();
        await story.CreateAsync(OneKey + InKey);
        await story.ExecuteAsync("INSERT INTO {m.room} (id, b) VALUES (1, 7)");
        await story.ExecuteAsync($"INSERT INTO {{m.slot}} {Slots}");

        var rekeyed = room == TwoKeys;
        var written = story.Written(room + OutOfKey);

        await story.AppliesAsync(
            written
                .Replace("keep room            // drop room", $"{verb} room")
                .Replace("  todo", LeavingKey(verb == "keep", rekeyed))
        );

        await story.IsDoneAsync(room + OutOfKey);

        await story.HasAsync(
            verb == "keep"
                ? "SELECT room_id, id, day FROM {m.slot}"
                : "SELECT 1, id, day FROM {m.slot}",
            "1|5|3",
            "1|6|4"
        );
    }

    [Test]
    public async Task A_reference_leaves_the_key_before_that_of_an_external_entity_changes()
    {
        await using var story = await Story.BeginAsync(RoomOfAnother, SqliteRoomOfAnother);

        await story.CreateAsync("external " + OneKey + InKey);

        await story.ExecuteAsync($"INSERT INTO {{m.slot}} {Slots}");

        const string project = "external " + TwoKeys + OutOfKey;
        var written = story.Written(project);
        await Assert.That(written).Contains("The key of `Room` waits for `Slot.room`");
        await Assert.That(written).DoesNotContain("external entity");

        await story.AppliesAsync(
            WithoutTheWait(written).Replace("  todo", LeavingKey(isKept: true, rekeyed: false))
        );

        await story.CreateAsync(project);
        await story.IsDoneAsync(project);
        await story.HasAsync("SELECT room_id, id, day FROM {m.slot}", "1|5|3", "1|6|4");
    }

    [Test]
    public async Task A_kept_entity_comes_back_without_its_reference_before_the_key_changes()
    {
        await using var story = await Story.BeginAsync(RoomOfAnother, SqliteRoomOfAnother);

        await story.CreateAsync(
            "external " + OneKey + "entity Slot { id: Int @primary; room: Room }"
        );

        await story.ExecuteAsync("INSERT INTO {m.slot} (id, room_id) VALUES (5, 1)");
        await story.CreateAsync("external " + OneKey);

        const string project = "external " + TwoKeys + "entity Slot { id: Int @primary }";
        var written = story.Written(project);
        await Assert.That(written).Contains("The key of `Room` waits for `Slot.room`");

        await story.AppliesAsync(WithoutTheWait(written));
        await story.CreateAsync(project);
        await story.IsDoneAsync(project);
        await story.HasAsync("SELECT id, room_id FROM {m.slot}", "5|1");
    }

    [Test]
    public async Task A_kept_entity_does_not_come_back_over_a_key_that_changed_meanwhile()
    {
        await using var story = await Story.BeginAsync(RoomOfAnother, SqliteRoomOfAnother);

        await story.CreateAsync(
            "external " + OneKey + "entity Slot { id: Int @primary; room: Room }"
        );

        await story.ExecuteAsync("INSERT INTO {m.slot} (id, room_id) VALUES (5, 1)");
        await story.CreateAsync("external " + TwoKeys);

        const string project = "external " + TwoKeys + "entity Slot { id: Int @primary }";
        var written = story.Written(project);

        await Assert
            .That(written)
            .Contains("its column has to go first, with its data")
            .And.Contains("// alter entity Slot { drop room }")
            .And.DoesNotContain("restore");

        await story.AppliesAsync("module m; alter entity Slot { drop room }");
        await story.CreateAsync(project);
        await story.IsDoneAsync(project);
        await story.HasAsync("SELECT id FROM {m.slot}", "5");
    }

    [Test]
    public async Task A_kept_entity_comes_back_as_the_key_becomes_wider()
    {
        await using var story = await Story.BeginAsync(RoomOfAnother, SqliteRoomOfAnother);

        await story.CreateAsync(
            "external " + OneKey + "entity Slot { id: Int @primary; room: Room }"
        );

        await story.ExecuteAsync("INSERT INTO {m.slot} (id, room_id) VALUES (5, 1)");
        await story.CreateAsync("external " + OneKey);
        await story.OnPostgreSqlAsync("ALTER TABLE m.room ALTER COLUMN id TYPE bigint");

        var project =
            "external "
            + OneKey.Replace("id: Int", "id: Long")
            + "entity Slot { id: Int @primary }";

        await story.CreateAsync(project);
        await story.IsDoneAsync(project);
        await story.HasAsync("SELECT id, room_id FROM {m.slot}", "5|1");
        await story.AppliesAsync("module m; alter entity Slot { drop room }");
    }

    [Test]
    public async Task A_new_reference_waits_for_the_key_and_what_leaves_does_not()
    {
        await using var story = await Story.BeginAsync(RoomOfAnother, SqliteRoomOfAnother);
        await story.CreateAsync("external " + OneKey + InKey);
        await story.ExecuteAsync($"INSERT INTO {{m.slot}} {Slots}");

        const string project =
            "external "
            + TwoKeys
            + "entity Slot { main: Room?; id: Int; day: Int; rules { primary(id, day) } }";

        var written = story.Written(project);
        await Assert.That(written).Contains("`Slot.main` is new, and comes with the key.");

        await story.AppliesAsync(
            WithoutTheWait(written).Replace("  todo", LeavingKey(isKept: true, rekeyed: false))
        );

        await story.CreateAsync(project);
        await story.IsDoneAsync(project);
        await story.ExecuteAsync("UPDATE {m.slot} SET main_b = 7, main_id = 1 WHERE id = 5");

        await story.HasAsync(
            "SELECT room_id, id, main_b, main_id FROM {m.slot} WHERE id = 5",
            "1|5|7|1"
        );
    }

    [Test]
    public async Task A_reference_in_the_key_that_was_kept_over_another_goes_as_the_file_says()
    {
        await using var story = await Story.BeginAsync(RoomOfAnother, SqliteRoomOfAnother);

        await story.CreateAsync(
            "external "
                + OneKey
                + "entity Slot { id: Int; room: Room; rules { primary(room, id) } }"
        );

        await story.ExecuteAsync("INSERT INTO {m.slot} (id, room_id) VALUES (5, 1)");
        await story.CreateAsync("external " + TwoKeys);

        const string project = "external " + TwoKeys + "entity Slot { id: Int @primary }";
        const string advice = "declare { alter entity Slot { drop room } } run { todo }";
        await Assert.That(story.Written(project)).Contains("// " + advice);

        const string keyless = """

            postgres::sql { ALTER TABLE m.slot DROP CONSTRAINT slot_pkey; ALTER TABLE m.slot DROP COLUMN room_id; }
            sqlite::sql {
              CREATE TABLE "m.new" ("id" INTEGER NOT NULL);
              INSERT INTO "m.new" SELECT id FROM "m.slot";
              DROP TABLE "m.slot";
              ALTER TABLE "m.new" RENAME TO "m.slot";
            }

            """;

        const string keyed = """
              postgres::sql { ALTER TABLE m.slot ADD CONSTRAINT slot_pkey PRIMARY KEY (id); }
              sqlite::sql {
                CREATE TABLE "m.new" ("id" INTEGER NOT NULL PRIMARY KEY);
                INSERT INTO "m.new" SELECT id FROM "m.slot";
                DROP TABLE "m.slot";
                ALTER TABLE "m.new" RENAME TO "m.slot";
              }
            """;

        await story.AppliesAsync("module m\n" + advice.Replace(" todo ", keyless) + "\n");
        await story.AppliesAsync(story.Written(project).Replace("  todo", keyed));
        await story.IsDoneAsync(project);
        await story.HasAsync("SELECT id FROM {m.slot}", "5");
    }

    // What is kept has the columns of its table, or the 'drop' that comes later finds none.
    [Test]
    [Arguments(OneKey)]
    [Arguments(TwoKeys)]
    public async Task An_entity_leaves_that_an_external_one_referred_to(string room)
    {
        await using var story = await Story.BeginAsync(
            RoomOfAnother + "CREATE TABLE m.visit (id int PRIMARY KEY, stay_id int NOT NULL);",
            SqliteRoomOfAnother
                + "CREATE TABLE \"m.visit\" (id INTEGER PRIMARY KEY NOT NULL, stay_id INTEGER NOT NULL);"
        );

        await story.CreateAsync(
            "external "
                + OneKey
                + "entity Stay { id: Int @primary; room: Room } external entity Visit { id: Int @primary; stay: Stay }"
        );

        await story.ExecuteAsync("INSERT INTO {m.stay} (id, room_id) VALUES (5, 1)");
        var project = "external " + room + "external entity Visit { id: Int @primary }";
        await story.AppliesAsync(WithoutTheWait(story.Written(project)));

        if (room == TwoKeys)
        {
            await story.CreateAsync(project);
        }

        await story.IsDoneAsync(project);
        await story.HasAsync("SELECT id, room_id FROM {m.stay}", "5|1");
        await story.AppliesAsync("module m; alter entity Stay { drop room }");
        await story.HasAsync("SELECT id FROM {m.stay}", "5");
    }

    // #345: the external entity lets go of it, and has its new key in the next migration, with a new entity that refers to it.
    [Test]
    public async Task An_entity_leaves_that_the_external_one_of_the_key_referred_to()
    {
        await using var story = await Story.BeginAsync(
            RoomOfAnother + "ALTER TABLE m.room ADD COLUMN last_id int;",
            SqliteRoomOfAnother + "ALTER TABLE \"m.room\" ADD COLUMN last_id INTEGER;"
        );

        await story.CreateAsync(
            "external entity Room { id: Int @primary; b: Int; last: Stay? } entity Stay { id: Int @primary; room: Room }"
        );

        await story.ExecuteAsync("INSERT INTO {m.stay} (id, room_id) VALUES (5, 1)");

        const string project =
            "external " + TwoKeys + "entity Visit { id: Int @primary; room: Room }";

        await story.AppliesAsync(WithoutTheWait(story.Written(project)));
        await story.CreateAsync(project);

        await story.IsDoneAsync(project);
        await story.ExecuteAsync("INSERT INTO {m.visit} (id, room_b, room_id) VALUES (2, 7, 1)");
        await story.HasAsync("SELECT id, room_id FROM {m.stay}", "5|1");
        await story.AppliesAsync("module m; alter entity Stay { drop room }");
        await story.HasAsync("SELECT id FROM {m.stay}", "5");
    }

    // #345: the key that went and came back is the one that the kept column holds.
    [Test]
    public async Task A_kept_entity_comes_back_once_the_key_is_what_it_was()
    {
        await using var story = await Story.BeginAsync(RoomOfAnother, SqliteRoomOfAnother);
        const string plain = "external " + OneKey + "entity Slot { id: Int @primary }";

        await story.CreateAsync(
            "external " + OneKey + "entity Slot { id: Int @primary; room: Room }"
        );

        await story.ExecuteAsync("INSERT INTO {m.slot} (id, room_id) VALUES (5, 1)");
        await story.CreateAsync("external " + OneKey);
        await story.CreateAsync("external " + TwoKeys);

        await story.CreateAsync(plain);

        await story.IsDoneAsync(plain);
        await story.HasAsync("SELECT id, room_id FROM {m.slot}", "5|1");
    }

    [Test]
    [Arguments(OneKey)]
    [Arguments(TwoKeys)]
    public async Task An_entity_leaves_as_a_reference_to_it_takes_another_target(string room)
    {
        await using var story = await Story.BeginAsync(RoomOfAnother, SqliteRoomOfAnother);
        const string other = "entity Hotel { id: Int @primary } ";

        await story.CreateAsync(
            "external "
                + OneKey
                + other
                + "entity Stay { id: Int @primary; room: Room } entity Bill { id: Int @primary; of: Stay }"
        );

        await story.ExecuteAsync("INSERT INTO {m.hotel} (id) VALUES (9)");
        await story.ExecuteAsync("INSERT INTO {m.stay} (id, room_id) VALUES (5, 1)");
        await story.ExecuteAsync("INSERT INTO {m.bill} (id, of_id) VALUES (3, 5)");
        var project = "external " + room + other + "entity Bill { id: Int @primary; of: Hotel }";

        const string run = """
              postgres::sql {
                ALTER TABLE m.bill DROP CONSTRAINT bill_of_id_fkey;
                UPDATE m.bill SET of_id = 9;
                ALTER TABLE m.bill ADD CONSTRAINT bill_of_id_fkey FOREIGN KEY (of_id) REFERENCES m.hotel (id);
              }
              sqlite::sql {
                CREATE TABLE "m.new" ("id" INTEGER NOT NULL, "of_id" INTEGER NOT NULL, CONSTRAINT "bill_pkey" PRIMARY KEY ("id"), CONSTRAINT "bill_of_id_fkey" FOREIGN KEY ("of_id") REFERENCES "m.hotel" ("id"));
                INSERT INTO "m.new" SELECT id, 9 FROM "m.bill";
                DROP TABLE "m.bill";
                ALTER TABLE "m.new" RENAME TO "m.bill";
              }
            """;

        await story.AppliesAsync(WithoutTheWait(story.Written(project)).Replace("  todo", run));

        if (room == TwoKeys)
        {
            await story.CreateAsync(project);
        }

        await story.IsDoneAsync(project);
        await story.HasAsync("SELECT id, of_id FROM {m.bill}", "3|9");
        await story.AppliesAsync("module m; alter entity Stay { drop room }");
        await story.HasAsync("SELECT id FROM {m.stay}", "5");
    }

    // As the file says: the 'todo' of the key that waits is taken away.
    private static string WithoutTheWait(string written) =>
        string.Join('\n', written.Split('\n').Where(x => x != "todo"));

    private static string LeavingKey(bool isKept, bool rekeyed)
    {
        var column = isKept ? "ALTER COLUMN room_id DROP NOT NULL" : "DROP COLUMN room_id";
        var (made, read) = isKept ? ("\"room_id\" INTEGER, ", "room_id, ") : ("", "");

        var room = rekeyed
            ? "ALTER TABLE m.room DROP CONSTRAINT room_pkey; ALTER TABLE m.room ADD CONSTRAINT room_pkey PRIMARY KEY (b, id);"
            : "";

        var sqliteRoom = rekeyed
            ? """
                CREATE TABLE "m.old" AS SELECT id, b FROM "m.room";
                DROP TABLE "m.room";
                CREATE TABLE "m.room" ("id" INTEGER NOT NULL, "b" INTEGER NOT NULL, CONSTRAINT "room_pkey" PRIMARY KEY ("b", "id"));
                INSERT INTO "m.room" SELECT id, b FROM "m.old";
                DROP TABLE "m.old";
                """
            : "";

        return $$"""
              postgres::sql {
                ALTER TABLE m.slot DROP CONSTRAINT slot_room_id_fkey;
                ALTER TABLE m.slot DROP CONSTRAINT slot_pkey;
                ALTER TABLE m.slot {{column}};
                ALTER TABLE m.slot ADD CONSTRAINT slot_pkey PRIMARY KEY (id, day);
                {{room}}
              }
              sqlite::sql {
                CREATE TABLE "m.new" ({{made}}"id" INTEGER NOT NULL, "day" INTEGER NOT NULL, CONSTRAINT "slot_pkey" PRIMARY KEY ("id", "day"));
                INSERT INTO "m.new" SELECT {{read}}id, day FROM "m.slot";
                DROP TABLE "m.slot";
                ALTER TABLE "m.new" RENAME TO "m.slot";
                {{sqliteRoom}}
              }
            """;
    }

    /// <summary>The migrations of one project, applied one by one to a database of each kind.</summary>
    private sealed class Story : IAsyncDisposable
    {
        private readonly AppliedDatabase _postgres;
        private readonly SqliteAppliedDatabase _sqlite = SqliteAppliedDatabase.Create();
        private readonly List<string> _texts = [];

        private Story(AppliedDatabase postgres) => _postgres = postgres;

        public static async Task<Story> BeginAsync(string postgres = "", string sqlite = "")
        {
            var story = new Story(await AppliedDatabase.CreateAsync());

            if (postgres.Length > 0)
            {
                await story._postgres.ExecuteAsync(postgres);
                await story._sqlite.ExecuteAsync(sqlite);
            }

            return story;
        }

        public async ValueTask DisposeAsync()
        {
            await _postgres.DisposeAsync();
            await _sqlite.DisposeAsync();
        }

        /// <summary>What <c>create</c> writes for the schema, over what was applied.</summary>
        public string Written(string schema)
        {
            var declared = DeclaredSchema.Read(
                [new SchemaSource("schema/m.goql", "module m; " + schema, "snake_case")],
                NamingConvention.SnakeCase
            );

            var plan = ClosedPlan.Of(
                _texts.Count == 0
                    ? []
                    : [.. Directory([.. _texts]).Directory.Files.Select(x => x.File)],
                _texts.Count == 0
                    ? SourceGeneration.Replay.SchemaState.Empty
                    : Directory([.. _texts]).Directory.Replayed.Final,
                SchemaShape.Of(declared.Modules, NamingConvention.SnakeCase),
                NamingConvention.SnakeCase,
                declared.Extensions
            );

            return plan.Refused.Count == 0
                ? plan.Text
                : throw new InvalidOperationException(
                    string.Join("\n", plan.Refused.Select(x => x.Message))
                );
        }

        /// <summary>Applies what <c>create</c> writes, as it is.</summary>
        public Task CreateAsync(string schema) => AppliesAsync(Written(schema));

        public async Task AppliesAsync(string text)
        {
            _texts.Add(text);

            var report = await new MigrationApplier(
                _postgres.DataSource,
                AppliedDatabase.ToolVersion
            ).ApplyAsync(Directory([.. _texts]), allowDestructive: true);

            await Assert.That(report.Refusal?.Message).IsNull();
            await _sqlite.AppliesAsync([.. _texts]);
        }

        /// <summary>That there is nothing left to write, and that both databases are what the files say.</summary>
        public async Task IsDoneAsync(string schema)
        {
            await Assert.That(Written(schema)).IsEmpty();

            var postgres = await new MigrationStatusReader(
                Directory([.. _texts]).Directory,
                PostgreSqlMigrationDatabase.Instance
            ).ReadAsync(_postgres.DataSource, project: null);

            var sqlite = await new MigrationStatusReader(
                SqliteDirectory([.. _texts]).Directory,
                SqliteMigrationDatabase.Instance
            ).ReadAsync(_sqlite.DataSource, project: null);

            foreach (var status in new[] { postgres, sqlite })
            {
                await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
                await Assert.That(status.Divergences.Select(x => x.Message)).IsEmpty();
            }
        }

        /// <summary>What another owner does to a table of PostgreSQL; SQLite has one type of integer.</summary>
        public Task OnPostgreSqlAsync(string sql) => _postgres.ExecuteAsync(sql);

        /// <summary>Runs a statement in which a table is <c>{schema.table}</c>.</summary>
        public async Task ExecuteAsync(string sql)
        {
            await _postgres.ExecuteAsync(ForPostgreSql(sql));
            await _sqlite.ExecuteAsync(ForSqlite(sql));
        }

        public async Task HasAsync(string query, params string[] rows)
        {
            await Assert.That(await _postgres.RowsAsync(ForPostgreSql(query))).IsEquivalentTo(rows);

            await Assert.That(await _sqlite.RowsAsync(ForSqlite(query))).IsEquivalentTo(rows);
        }

        private static string ForPostgreSql(string sql) => sql.Replace("{", "").Replace("}", "");

        private static string ForSqlite(string sql) => sql.Replace("{", "\"").Replace("}", "\"");
    }
}
