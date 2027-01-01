using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// #363: the way out that the release notes give for a file that a database ran before it was refused, step by step.
/// </summary>
public sealed class SmallerSizeAlreadyRunTests
{
    private const string Text = "@postgres::column_type(\"text\")";
    private const string Hall = "entity Hall { code: String(20) @primary " + Text + " }";

    private const string Init =
        "create module app; create "
        + Hall
        + "; create entity Booking { id: Int @primary; room: String(20)? "
        + Text
        + " }";

    private const string Keep = "module app; alter entity Booking { keep room }";

    private const string Refused =
        "module app; alter entity Booking { restore room: Hall?; alter room: String(5)? "
        + Text
        + " }";

    private const string Note = "module app; alter entity Booking { add note: String? }";

    private const string Project =
        "module app; "
        + Hall
        + " entity Booking { id: Int @primary; room: String(5)? "
        + Text
        + "; note: String? }";

    private const string Shortening = """
          postgres::sql { UPDATE app.booking SET room = left(room, 5) WHERE length(room) > 5; }
          sqlite::sql {
            UPDATE "app.booking" SET room = substr(room, 1, 5) WHERE length(room) > 5;
            ALTER TABLE "app.booking" DROP CONSTRAINT "booking_room_size";
            ALTER TABLE "app.booking" ADD CONSTRAINT "booking_room_size" CHECK (length("room") <= 5);
          }
        """;

    // The size of the key, as the release notes say to write.
    private static readonly string Corrected = Refused.Replace("String(5)", "String(20)");

    private static readonly string[] Ran = [Init, Keep, Refused, Note];
    private static readonly string[] Files = [Init, Keep, Corrected, Note];

    [Test]
    public async Task On_PostgreSql_the_corrected_file_is_recorded_again_as_converted()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion);
        await IsAppliedAsync(applier, Directory(Files));

        // The file had no SQL on PostgreSQL with either size, so that the hash is all that the older version left otherwise.
        await database.ExecuteAsync(
            $"UPDATE goodb.migration_history SET hash = '{MigrationHash.Of(Refused).Value}' WHERE name = 'm3'"
        );

        await database.ExecuteAsync(
            "INSERT INTO app.booking (id, room) VALUES (1, 'longer than five')"
        );

        await Assert.That(RefusalOf(() => Directory(Ran))).StartsWith("ORM255");

        var stopped = await applier.ApplyAsync(Directory(Files));
        await Assert.That(stopped.Refusal?.Code).IsEqualTo("ORM240");

        var marked = await new ConvertedMigrationRecorder(
            Directory(Files),
            database.DataSource
        ).MarkConvertedAsync([]);

        await Assert.That(marked.Refusal?.Message).IsNull();
        await Assert.That(marked.Migrations).IsEquivalentTo(["0003_m3"]);
        await IsUpToDateAsync(Files);

        string[] finished = [.. Files, Written(Files).Replace("  todo", Shortening)];
        await IsAppliedAsync(applier, Directory(finished));
        await IsUpToDateAsync(finished);

        await Assert.That(Written(finished)).IsEmpty();

        await Assert
            .That(await database.RowsAsync("SELECT room FROM app.booking"))
            .IsEquivalentTo(["longe"]);

        async Task IsUpToDateAsync(string[] texts) =>
            await HasNothingToSayAsync(
                await new MigrationStatusReader(
                    Directory(texts).Directory,
                    PostgreSqlMigrationDatabase.Instance
                ).ReadAsync(database.DataSource, project: null)
            );
    }

    [Test]
    public async Task On_Sqlite_the_corrected_file_is_recorded_again_by_hand()
    {
        const string history = "SELECT name, sql FROM goodb_migration_history WHERE name = 'm3'";

        const string table =
            "SELECT sql LIKE '%CHECK (length(\"room\") <= 5)%' FROM sqlite_master WHERE name = 'app.booking'";

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Files);

        // The older version made the CHECK of 5, and kept it in its history.
        await database.ExecuteAsync(
            $"""
            ALTER TABLE "app.booking" DROP CONSTRAINT "booking_room_size";
            ALTER TABLE "app.booking" ADD CONSTRAINT "booking_room_size" CHECK (length("room") <= 5);
            UPDATE goodb_migration_history SET hash = '{MigrationHash.Of(
                Refused
            ).Value}', sql = replace(sql, '<= 20', '<= 5') WHERE name = 'm3';
            INSERT INTO "app.booking" (id, room) VALUES (1, 'five5');
            """
        );

        await Assert.That((await database.RowsAsync(history)).Single()).Contains("<= 5)");
        await Assert.That(RefusalOf(() => SqliteDirectory(Ran))).StartsWith("ORM255");

        var stopped = await database.ApplyAsync(Files);
        await Assert.That(stopped.Refusal?.Code).IsEqualTo("ORM240");

        var converted = await new ConvertedMigrationRecorder(
            SqliteDirectory(Files),
            database.DataSource,
            emptyDatabase: SqliteAppliedDatabase.EmptyInMemory
        ).MarkConvertedAsync([]);

        await Assert.That(converted.Refusal?.Message).Contains("0003_m3 does not run what it ran");

        var recorder = new MigrationRecorder(
            SqliteDirectory(Files),
            database.DataSource,
            SqliteAppliedDatabase.ToolVersion
        );

        foreach (var name in new[] { "m4", "m3" })
        {
            await Assert.That((await recorder.ForgetAsync(name)).Refusal?.Message).IsNull();
        }

        foreach (var name in new[] { "m3", "m4" })
        {
            await Assert.That((await recorder.MarkAppliedAsync(name)).Refusal?.Message).IsNull();
        }

        await IsUpToDateAsync(database, Files);

        string[] finished = [.. Files, Written(Files).Replace("  todo", Shortening)];

        // The one has the smaller CHECK already, and a new one the larger: the SQL of the new file is right for both.
        await using var fresh = SqliteAppliedDatabase.Create();

        foreach (var one in new[] { database, fresh })
        {
            await one.AppliesAsync(finished);
            await IsUpToDateAsync(one, finished);
            await Assert.That(await one.RowsAsync(table)).IsEquivalentTo(["1"]);
            await Assert.That(await one.DifferenceAsync(finished)).IsEmpty();
        }

        await Assert.That(Written(finished)).IsEmpty();

        static async Task IsUpToDateAsync(SqliteAppliedDatabase one, string[] texts) =>
            await HasNothingToSayAsync(
                await new MigrationStatusReader(
                    SqliteDirectory(texts).Directory,
                    SqliteMigrationDatabase.Instance
                ).ReadAsync(one.DataSource, project: null)
            );
    }

    private static async Task IsAppliedAsync(MigrationApplier applier, IMigrationSource source)
    {
        var report = await applier.ApplyAsync(source, allowDestructive: true);

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    private static async Task HasNothingToSayAsync(MigrationStatus status)
    {
        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(status.Divergences.Select(x => x.Message)).IsEmpty();
    }

    private static string RefusalOf(Action read)
    {
        try
        {
            read();
        }
        catch (InvalidOperationException refused)
        {
            return refused.Message;
        }

        return string.Empty;
    }

    /// <summary>What <c>create</c> writes for the project over these files.</summary>
    private static string Written(string[] texts)
    {
        var directory = Directory(texts).Directory;

        var declared = DeclaredSchema.Read(
            [new SchemaSource("schema/app.goql", Project, "snake_case")],
            NamingConvention.SnakeCase
        );

        return ClosedPlan
            .Of(
                [.. directory.Files.Select(x => x.File)],
                directory.Replayed.Final,
                SchemaShape.Of(declared.Modules, NamingConvention.SnakeCase),
                NamingConvention.SnakeCase,
                declared.Extensions
            )
            .Text;
    }
}
