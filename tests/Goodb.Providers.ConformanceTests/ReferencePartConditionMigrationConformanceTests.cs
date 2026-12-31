using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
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
/// The migrations of a check and of the condition of an index that read one part of a reference (096, #290), on
/// PostgreSQL and SQLite: made, renamed, adopted and asked about.
/// </summary>
public sealed class ReferencePartConditionMigrationConformanceTests
{
    private const string Room =
        "entity Room { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } }";

    private const string Members =
        "id: Int @primary; tenant_id: Int; kind: String; room: Room? by (tenant_id shared, id); ";

    private const string Check =
        "check((kind == \"Class\") == (room.id is not null), name: \"class_has_room\")";

    private const string Index =
        "index(room.id, tenant_id, where: room.id is not null, name: \"seat_room\")";

    private const string SharedIndex =
        "unique(kind, where: room.tenant_id is null, name: \"seat_roomless\")";

    private const string Bare =
        "create module school; create " + Room + "; create entity Seat { " + Members + "}";

    private const string Created =
        "create module school; create "
        + Room
        + "; create entity Seat { "
        + Members
        + "rules { "
        + Check
        + "; "
        + Index
        + "; "
        + SharedIndex
        + " } }";

    [Test]
    [Arguments("", "room", "id")]
    [Arguments("module school; alter entity Seat { rename room to hall }", "hall", "id")]
    [Arguments("module school; alter entity Room { rename id to number }", "room", "number")]
    public async Task The_rules_read_the_column_of_the_part_through_a_rename(
        string rename,
        string reference,
        string part
    )
    {
        var texts = rename.Length == 0 ? new[] { Created } : new[] { Created, rename };
        var column = $"{reference}_{part}";

        var taken = "(1, 1, 'Class', 5), (2, 1, 'Break', NULL)";
        var refused = "(3, 1, 'Class', NULL)";

        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, texts);
        await database.ExecuteAsync(OneRoom("school.room", part));
        await database.ExecuteAsync(Seats("school.seat", column, taken));

        await Assert
            .That(async () => await database.ExecuteAsync(Seats("school.seat", column, refused)))
            .Throws<Exception>()
            .WithMessageContaining("class_has_room");

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);
        await sqlite.ExecuteAsync(OneRoom("\"school.room\"", part));
        await sqlite.ExecuteAsync(Seats("\"school.seat\"", column, taken));

        await Assert
            .That(async () => await sqlite.ExecuteAsync(Seats("\"school.seat\"", column, refused)))
            .Throws<Exception>()
            .WithMessageContaining("class_has_room");

        await Assert.That(await sqlite.DifferenceAsync(texts)).IsEmpty();

        await Assert
            .That((await IndexDrift.StatusAsync(database, texts)).Standing)
            .IsEqualTo(Standing.UpToDate);

        await Assert
            .That((await IndexDrift.StatusAsync(sqlite, texts)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    // What 'create' writes over a table without the rules is what a new table has.
    [Test]
    public async Task The_rules_are_added_and_taken_away_by_what_create_writes()
    {
        var project =
            $"{Room} entity Seat {{ {Members}rules {{ {Check}; {Index}; {SharedIndex} }} }}";

        var added = Authored([Bare], project);
        var removed = Authored([Bare, added], $"{Room} entity Seat {{ {Members}}}");
        var texts = new[] { Bare, added, removed };

        await Assert.That(added).Contains("room.id is not null");
        await Assert.That(Authored([Bare, added], project)).IsEmpty();

        foreach (var count in new[] { 2, 3 })
        {
            await using var database = await AppliedDatabase.CreateAsync();
            await AppliesAsync(database, texts[..count]);

            await using var sqlite = SqliteAppliedDatabase.Create();
            await sqlite.AppliesAsync(texts[..count]);
            await Assert.That(await sqlite.DifferenceAsync(texts[..count])).IsEmpty();
        }
    }

    // A kept table is as it was: a part that leaves the key, or takes another name, takes no rule of it away.
    [Test]
    [Arguments(
        "declare { alter entity Room { remove primary(tenant_id, id); add primary(tenant_id, number) } } "
            + "run { postgres::sql { ALTER TABLE school.room DROP CONSTRAINT room_pkey; "
            + "ALTER TABLE school.room ADD CONSTRAINT room_pkey PRIMARY KEY (tenant_id, number); }; "
            + "sqlite::sql { DROP TABLE \"school.room\"; CREATE TABLE \"school.room\" (\"tenant_id\" INTEGER NOT NULL, "
            + "\"id\" INTEGER NOT NULL, \"number\" INTEGER NOT NULL, CONSTRAINT \"room_pkey\" PRIMARY KEY (\"tenant_id\", \"number\")); } }"
    )]
    [Arguments("alter entity Room { rename id to code }")]
    public async Task A_kept_table_keeps_the_rules_over_a_part_that_changed(string change)
    {
        var texts = new[]
        {
            Created.Replace("id: Int; rules { primary", "id: Int; number: Int; rules { primary"),
            "module school; keep entity Seat",
            "module school; " + change,
        };

        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, texts);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT indexname FROM pg_indexes WHERE tablename = 'seat' AND indexname LIKE 'seat_room%' "
                        + "UNION ALL SELECT conname FROM pg_constraint WHERE conname = 'class_has_room'"
                )
            )
            .IsEquivalentTo(["seat_room", "seat_roomless", "class_has_room"]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);

        await Assert
            .That(
                await sqlite.RowsAsync(
                    "SELECT name FROM sqlite_master WHERE name LIKE '%seat_room%' "
                        + "UNION ALL SELECT 'class_has_room' FROM sqlite_master WHERE sql LIKE '%class_has_room%'"
                )
            )
            .Count()
            .IsEqualTo(3);

        await Assert
            .That((await IndexDrift.StatusAsync(database, texts)).Standing)
            .IsEqualTo(Standing.UpToDate);

        await Assert
            .That((await IndexDrift.StatusAsync(sqlite, texts)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    [Test]
    public async Task An_index_made_by_hand_is_adopted_by_the_part()
    {
        const string adopted =
            "module school; alter entity Seat { adopt " + Index + "; adopt " + SharedIndex + " }";

        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Bare);

        await database.ExecuteAsync(
            "CREATE INDEX seat_room ON school.seat (room_id, tenant_id) WHERE room_id IS NOT NULL; "
                + "CREATE UNIQUE INDEX seat_roomless ON school.seat (kind) "
                + "WHERE CASE WHEN room_id IS NOT NULL THEN tenant_id END IS NULL"
        );

        await AppliesAsync(database, Bare, adopted);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(Bare);

        await sqlite.ExecuteAsync(
            "CREATE INDEX seat_room ON \"school.seat\" (room_id, tenant_id) WHERE room_id IS NOT NULL; "
                + "CREATE UNIQUE INDEX seat_roomless ON \"school.seat\" (kind) "
                + "WHERE CASE WHEN room_id IS NOT NULL THEN tenant_id END IS NULL"
        );

        await sqlite.AppliesAsync(Bare, adopted);

        await Assert
            .That((await IndexDrift.StatusAsync(database, Bare, adopted)).Standing)
            .IsEqualTo(Standing.UpToDate);

        await Assert
            .That((await IndexDrift.StatusAsync(sqlite, Bare, adopted)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    private static string OneRoom(string table, string part) =>
        $"INSERT INTO {table} (tenant_id, {part}) VALUES (1, 5)";

    private static string Seats(string table, string column, string rows) =>
        $"INSERT INTO {table} (id, tenant_id, kind, {column}) VALUES {rows}";

    // Applies each file, and holds what the database then has to the schema.
    private static async Task AppliesAsync(AppliedDatabase database, params string[] texts)
    {
        var directory = Directory(texts);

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
    }

    private static string Authored(IReadOnlyList<string> texts, string project)
    {
        var state = MigrationReplay
            .Run(
                [
                    .. texts.Select(
                        (x, i) => MigrationParser.Parse($"migrations/{i + 1:0000}_m.goml", x)
                    ),
                ],
                NamingConvention.SnakeCase
            )
            .Final;

        var declared = DeclaredSchema.Read(
            [new SchemaSource("schema/school.goql", "module school; " + project, "snake_case")],
            NamingConvention.SnakeCase
        );

        return MigrationPlanner
            .Plan(
                state,
                SchemaShape.Of(declared.Modules, NamingConvention.SnakeCase),
                NamingConvention.SnakeCase,
                declared.Extensions
            )
            .Text;
    }
}
