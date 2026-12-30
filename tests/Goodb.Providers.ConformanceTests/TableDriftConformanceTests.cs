using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Status;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>031, "status": a table or a column that the database lacks (<c>ORM665</c>).</summary>
public sealed class TableDriftConformanceTests
{
    private const string Tables =
        "create module app; create entity app.Room { id: Int @primary }; "
        + "create entity app.Booking { id: Int @primary; room: app.Room; code: String @unique; day: Int; "
        + "rules { index(day, code); check(day > 0) } }; "
        + "create entity app.Plain { id: Int @primary }";

    private const string More = "alter entity app.Plain { add note: String? }";

    private static readonly (string, string)[] Files = [("base", Tables), ("note", More)];

    private static async Task<MigrationStatus> PostgreSqlStatusAsync(
        string drop,
        params (string, string)[] files
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var directory = Directory(files.Length == 0 ? Files : files);
        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);

        await Assert.That(report.Refusal?.Message).IsNull();

        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(drop, connection);
            await command.ExecuteNonQueryAsync();
        }

        return await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, null);
    }

    private static async Task<MigrationStatus> SqliteStatusAsync(string drop)
    {
        await using var database = SqliteAppliedDatabase.Create();
        var directory = SqliteDirectory(Files);

        await Assert.That((await database.ApplyAsync(directory)).Refusal?.Message).IsNull();
        await database.ExecuteAsync(drop);

        return await new MigrationStatusReader(
            directory.Directory,
            SqliteMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, project: null);
    }

    private static async Task SaysOnlyAsync(MigrationStatus status, params string[] lines)
    {
        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM665"]);
        await Assert.That(status.Divergences[0].Message).IsEqualTo(string.Join('\n', lines));
        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
    }

    // With an index, a check and a key, or with none of them; and the key of another table to it.
    [Test]
    [Arguments("app.booking")]
    [Arguments("app.plain")]
    public async Task A_dropped_table_of_PostgreSql_is_told_and_nothing_of_it(string table)
    {
        var status = await PostgreSqlStatusAsync($"DROP TABLE {table} CASCADE");
        var parts = table.Split('.');

        await SaysOnlyAsync(
            status,
            $"The table \"{parts[0]}\".\"{parts[1]}\" is not there, which 0001_base made."
        );
    }

    [Test]
    [Arguments("app.booking")]
    [Arguments("app.plain")]
    [Arguments("app.room")]
    public async Task A_dropped_table_of_SQLite_is_told_and_nothing_of_it(string table)
    {
        var status = await SqliteStatusAsync($"DROP TABLE \"{table}\"");

        await SaysOnlyAsync(status, $"The table \"{table}\" is not there, which 0001_base made.");
    }

    // PostgreSQL drops the key of 'booking' with its target, and 'booking', which is there, lacks it.
    [Test]
    public async Task A_table_that_another_refers_to_is_told_and_so_is_the_key_that_the_other_lost()
    {
        var status = await PostgreSqlStatusAsync("DROP TABLE app.room CASCADE");

        await Assert
            .That(status.Divergences.Select(x => x.Code))
            .IsEquivalentTo(["ORM665", "ORM645"]);

        await Assert
            .That(status.Divergences[0].Message)
            .IsEqualTo("The table \"app\".\"room\" is not there, which 0001_base made.");

        await Assert.That(status.Divergences[1].Message).Contains("booking_room_id_fkey");
    }

    [Test]
    public async Task Dropped_columns_of_PostgreSql_are_one_line_and_nothing_of_them()
    {
        var status = await PostgreSqlStatusAsync(
            "ALTER TABLE app.booking DROP COLUMN day CASCADE, DROP COLUMN code CASCADE; "
                + "ALTER TABLE app.plain DROP COLUMN note"
        );

        await SaysOnlyAsync(
            status,
            "The table \"app\".\"booking\" lacks the columns \"code\" (made by 0001_base), \"day\" (made by 0001_base).",
            "The table \"app\".\"plain\" lacks the columns \"note\" (made by 0002_note)."
        );
    }

    [Test]
    public async Task A_dropped_column_of_SQLite_is_told_and_nothing_of_it()
    {
        var status = await SqliteStatusAsync("ALTER TABLE \"app.plain\" DROP COLUMN note");

        await SaysOnlyAsync(
            status,
            "The table \"app.plain\" lacks the columns \"note\" (made by 0002_note)."
        );
    }

    // The column is named as the schema of its table; 'day' is read by a check in SQL and is only in the 'include' of an index.
    [Test]
    public async Task Only_what_reads_a_dropped_column_of_PostgreSql_is_left_out()
    {
        var status = await PostgreSqlStatusAsync(
            "ALTER TABLE app.plain DROP CONSTRAINT plain_other_key; "
                + "ALTER TABLE app.plain DROP COLUMN app, DROP COLUMN day CASCADE",
            (
                "base",
                "create module app; create entity app.Plain { id: Int @primary; app: Int; day: Int; "
                    + "other: String @unique; rules { check(\"day > 0\", language: \"sql\", name: \"ck_day\"); "
                    + "postgres::index(other, include: (day)) } }"
            )
        );

        await Assert
            .That(status.Divergences.Select(x => x.Code))
            .IsEquivalentTo(["ORM665", "ORM645"]);

        await Assert.That(status.Divergences[1].Message).Contains("plain_other_key");
        await Assert.That(status.Divergences[1].Message).DoesNotContain("ck_day");
    }
}
