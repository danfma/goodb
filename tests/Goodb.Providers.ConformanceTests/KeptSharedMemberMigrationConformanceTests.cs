using Goodb.Migrations.Applying;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Features 031 and 040 on both databases: a member that a reference shares is dropped by the file that keeps its entity.
/// The file is refused before anything runs, and applies once it drops the reference first.
/// </summary>
public sealed class KeptSharedMemberMigrationConformanceTests
{
    private const string AllShared = """
        create module app
        create entity Room { id: Int @primary; number: Int @unique }
        create entity Booking { id: Int @primary; room_number: Int; room: Room by (number shared with room_number) }
        """;

    private const string SharedInPart = """
        create module app
        create entity Room { id: Int @primary; tenant_id: Int; code: Int; rules { unique(tenant_id, code) } }
        create entity Booking { id: Int @primary; tenant_id: Int; room: Room by (tenant_id shared, code) }
        """;

    private const string AllSharedRows =
        "sql { INSERT INTO app.room (id, number) VALUES (1, 7); INSERT INTO app.booking (id, room_number) VALUES (10, 7) }";

    private const string SharedInPartRows =
        "sql { INSERT INTO app.room (id, tenant_id, code) VALUES (1, 3, 7); INSERT INTO app.booking (id, tenant_id, room_code) VALUES (10, 3, 7) }";

    private const string SqliteAllSharedRows = """
        INSERT INTO "app.room" (id, number) VALUES (1, 7);
        INSERT INTO "app.booking" (id, room_number) VALUES (10, 7);
        """;

    private const string SqliteSharedInPartRows = """
        INSERT INTO "app.room" (id, tenant_id, code) VALUES (1, 3, 7);
        INSERT INTO "app.booking" (id, tenant_id, room_code) VALUES (10, 3, 7);
        """;

    [Test]
    [Arguments(AllShared, AllSharedRows, "room_number")]
    [Arguments(SharedInPart, SharedInPartRows, "tenant_id")]
    public async Task PostgreSql_is_left_as_it_was_until_the_reference_is_dropped(
        string school,
        string rows,
        string member
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion);
        var created = await applier.ApplyAsync(Directory(school, rows));
        await Assert.That(created.Refusal?.Message).IsNull();

        await Assert
            .That(async () =>
                await applier.ApplyAsync(Directory(school, rows, Kept($"drop {member}")))
            )
            .Throws<Exception>()
            .WithMessageContaining("write 'drop room' before this");

        await Assert
            .That(await database.RowsAsync($"SELECT {member} FROM app.booking"))
            .Count()
            .IsEqualTo(1);

        var report = await applier.ApplyAsync(
            Directory(school, rows, Kept($"drop room; drop {member}")),
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(await database.RowsAsync("SELECT id FROM app.booking")).HasSingleItem();
    }

    [Test]
    [Arguments(AllShared, SqliteAllSharedRows, "room_number")]
    [Arguments(SharedInPart, SqliteSharedInPartRows, "tenant_id")]
    public async Task Sqlite_is_left_as_it_was_until_the_reference_is_dropped(
        string school,
        string rows,
        string member
    )
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(school);
        await database.ExecuteAsync(rows);
        var before = await database.EverythingAsync();

        await Assert
            .That(async () => await database.ApplyAsync(school, Kept($"drop {member}")))
            .Throws<Exception>()
            .WithMessageContaining("write 'drop room' before this");

        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);

        await database.AppliesAsync(school, Kept($"drop room; drop {member}"));

        await Assert
            .That(await database.RowsAsync("SELECT id FROM \"app.booking\""))
            .IsEquivalentTo(["10"]);
    }

    // Kept after the member left, the reference took the columns of one that shares nothing, and its values were gone.
    [Test]
    public async Task Sqlite_keeps_the_value_of_a_reference_that_is_kept_before_the_member_leaves()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(SharedInPart);
        await database.ExecuteAsync(SqliteSharedInPartRows);
        var before = await database.EverythingAsync();

        await Assert
            .That(async () =>
                await database.ApplyAsync(SharedInPart, Altered("drop tenant_id; keep room"))
            )
            .Throws<Exception>()
            .WithMessageContaining("write 'keep room' before this");

        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);

        await database.AppliesAsync(SharedInPart, Altered("keep room; drop tenant_id"));

        await Assert
            .That(await database.RowsAsync("SELECT id, room_code FROM \"app.booking\""))
            .IsEquivalentTo(["10|7"]);
    }

    [Test]
    public async Task PostgreSql_keeps_the_value_of_a_reference_that_is_kept_before_the_member_leaves()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion);
        var created = await applier.ApplyAsync(Directory(SharedInPart, SharedInPartRows));
        await Assert.That(created.Refusal?.Message).IsNull();

        await Assert
            .That(async () =>
                await applier.ApplyAsync(
                    Directory(SharedInPart, SharedInPartRows, Altered("drop tenant_id; keep room"))
                )
            )
            .Throws<Exception>()
            .WithMessageContaining("write 'keep room' before this");

        var report = await applier.ApplyAsync(
            Directory(SharedInPart, SharedInPartRows, Altered("keep room; drop tenant_id")),
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(await database.RowsAsync("SELECT id, room_code FROM app.booking"))
            .IsEquivalentTo(["10|7"]);
    }

    private static string Altered(string changes) =>
        $"module app\nalter entity Booking {{ {changes} }}";

    private static string Kept(string changes) =>
        $"module app\nalter entity Booking {{ {changes} }}\nkeep entity Booking";
}
