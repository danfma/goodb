using System.Globalization;
using Goodb.Providers.ConformanceTests.Schema.Calendar;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What Goodb leaves in a SQLite file, and what it reads of what others left there.</summary>
public sealed class SqliteStorageTests
{
    // What earlier versions and std::now() stored, and what another tool may have stored.
    private const string OldRows = """
        INSERT INTO "calendar.host" ("id", "since") VALUES
            (1, '2024-01-01 10:00:00'),
            (2, '2024-01-01 10:00:00.5'),
            (3, '2024-01-01 10:00:00.1234567'),
            (4, '2024-01-01T10:00:00Z'),
            (5, '2024-01-01 07:00:00-03:00')
        """;

    [Test]
    public async Task Old_formats_are_read_as_UTC()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await Execute(harness, OldRows);
        await using var session = await harness.Factory.OpenSessionAsync();
        var read = new List<string>();

        for (var id = 1; id <= 5; id++)
        {
            read.Add(Text((await session.GetAsync(new HostKey(id)))!.Since));
        }

        await Assert
            .That(string.Join(' ', read))
            .IsEqualTo(
                "2024-01-01T10:00:00.0000000Z 2024-01-01T10:00:00.5000000Z 2024-01-01T10:00:00.1234560Z "
                    + "2024-01-01T10:00:00.0000000Z 2024-01-01T10:00:00.0000000Z"
            );
    }

    // A column another tool declared as REAL holds a Julian day, which the driver converts.
    [Test]
    public async Task Julian_day_is_read_as_UTC()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await Execute(
            harness,
            """
            DROP TABLE "calendar.host";
            CREATE TABLE "calendar.host" ("id" INTEGER PRIMARY KEY, "since" REAL);
            INSERT INTO "calendar.host" VALUES (1, 2460311.0);
            """
        );

        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(Text((await session.GetAsync(new HostKey(1)))!.Since))
            .IsEqualTo("2024-01-01T12:00:00.0000000Z");
    }

    [Test]
    public async Task Stored_text_has_one_format_whoever_supplies_the_instant()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            await session.AddHost(1, new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc));
            await session.AddMeetingNow(1, 1);
            await session.AddMeetingLiteral(2, 1);
        }

        var stored = await Strings(
            harness,
            """SELECT "since" FROM "calendar.host" UNION ALL SELECT "at" FROM "calendar.meeting" ORDER BY 1"""
        );

        await Assert.That(stored.Count).IsEqualTo(3);
        await Assert.That(stored).Contains("2024-01-01 10:00:00.000000");
        await Assert.That(stored).Contains("2024-01-01 13:00:00.123456");

        foreach (var text in stored)
        {
            await Assert.That(text).Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{6}$");
        }
    }

    // The statement the DateTime guide gives for rows stored by an earlier version.
    [Test]
    public async Task Documented_statement_rewrites_old_rows_in_the_fixed_format()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await Execute(harness, OldRows);

        await Execute(
            harness,
            """
            UPDATE "calendar.host"
            SET "since" = substr(CASE WHEN length("since") = 19 THEN "since" || '.' ELSE "since" END || '000000', 1, 26)
            WHERE "since" GLOB '????-??-?? ??:??:??*' AND substr("since", 20) NOT GLOB '*[^.0-9]*'
            """
        );

        var stored = await Strings(
            harness,
            """SELECT CAST("since" AS TEXT) FROM "calendar.host" ORDER BY "id" """
        );

        await Assert
            .That(string.Join('|', stored.Take(5)))
            .IsEqualTo(
                "2024-01-01 10:00:00.000000|2024-01-01 10:00:00.500000|2024-01-01 10:00:00.123456|"
                    + "2024-01-01T10:00:00Z|2024-01-01 07:00:00-03:00"
            );
    }

    private static string Text(DateTime value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static async Task Execute(ProviderHarness harness, string sql)
    {
        await using var connection = new SqliteConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> Strings(ProviderHarness harness, string sql)
    {
        await using var connection = new SqliteConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();

        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
