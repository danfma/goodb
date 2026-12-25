using System.Globalization;
using Goodb.Providers.ConformanceTests.Schema.Formats;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 027: what <c>docs/guides/existing-databases.md</c> says of values another tool stored in SQLite.
/// </summary>
public sealed class SqliteForeignFormatTests
{
    private const string Table = "\"formats.reading\"";
    private const string Guid = "0F8FAD5B-D9CB-469F-A165-70867728950E";

    private static readonly DateTime At = new(2024, 1, 31, 13, 45, 0, DateTimeKind.Utc);
    private static readonly DateTime Local = new(2024, 1, 31, 13, 45, 0);
    private static readonly DateOnly Day = new(2024, 1, 31);
    private static readonly TimeOnly Hour = new(13, 45);

    [Test]
    public async Task Goodb_writes_text_of_one_format_for_each_type()
    {
        await using var harness = await Create(
            "amount TEXT, key TEXT, at TEXT, day TEXT, hour TEXT, local TEXT"
        );
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddReading(
            1,
            1.50m,
            System.Guid.Parse(Guid),
            At,
            Day,
            Hour.Add(TimeSpan.FromMilliseconds(250))
        );
        await session.AddReading(2, 2m, System.Guid.Parse(Guid), At, Day, Hour);

        await Assert
            .That(
                await harness.RowsAsync(
                    $"SELECT amount, key, at, day, hour FROM {Table} ORDER BY id"
                )
            )
            .IsEquivalentTo([
                $"1.5 {Guid} 2024-01-31 13:45:00.000000 2024-01-31 13:45:00.2500000",
                $"2.0 {Guid} 2024-01-31 13:45:00.000000 2024-01-31 13:45:00",
            ]);
    }

    [Test]
    [Arguments("'0f8fad5b-d9cb-469f-a165-70867728950e'")]
    [Arguments("'0F8FAD5BD9CB469FA16570867728950E'")]
    [Arguments("X'5BAD8F0FCBD99F46A16570867728950E'")]
    public async Task A_Uuid_of_another_format_is_read_and_not_found(string stored)
    {
        await using var harness = await Create("amount, key, at, day, hour, local");
        await harness.ExecuteAsync($"INSERT INTO {Table} (id, key) VALUES (1, {stored})");
        await using var session = await harness.Factory.OpenSessionAsync();

        var read = (await session.Reading(1).ToListAsync()).Single();
        var found = await session.ReadingsOfKey(System.Guid.Parse(Guid)).ToListAsync();

        await Assert.That(read.Key).IsEqualTo(System.Guid.Parse(Guid));
        await Assert.That(found).IsEmpty();
    }

    [Test]
    public async Task A_reference_to_a_key_of_another_format_is_refused()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("sqlite");

        await harness.ExecuteAsync(
            "CREATE TABLE \"formats.owner\" (id TEXT PRIMARY KEY); "
                + "CREATE TABLE \"formats.pet\" (id INTEGER PRIMARY KEY, owner_id TEXT NOT NULL REFERENCES \"formats.owner\" (id)); "
                + $"INSERT INTO \"formats.owner\" VALUES ('{Guid.ToLowerInvariant()}')"
        );

        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.AddPet(1, System.Guid.Parse(Guid)))
            .Throws<SqliteException>()
            .WithMessageContaining("FOREIGN KEY");
    }

    [Test]
    [Arguments("'2024-01-31T13:45:00Z'")]
    [Arguments("'2024-01-31T10:45:00-03:00'")]
    [Arguments("'2024-01-31 13:45:00'")]
    [Arguments("2460341.0729166665")]
    public async Task A_DateTime_of_another_format_is_read_and_not_found(string stored)
    {
        await using var harness = await Create("amount, key, at, day, hour, local");
        await harness.ExecuteAsync($"INSERT INTO {Table} (id, at) VALUES (1, {stored})");
        await using var session = await harness.Factory.OpenSessionAsync();

        var read = (await session.Reading(1).ToListAsync()).Single();

        await Assert.That(read.At).IsEqualTo(At);
        await Assert.That(await session.ReadingsAt(At).ToListAsync()).IsEmpty();
    }

    [Test]
    public async Task A_LocalDateTime_with_a_T_is_read_and_not_found()
    {
        await using var harness = await Create("amount, key, at, day, hour, local");
        await harness.ExecuteAsync(
            $"INSERT INTO {Table} (id, local) VALUES (1, '2024-01-31T13:45:00')"
        );
        await using var session = await harness.Factory.OpenSessionAsync();

        var read = (await session.Reading(1).ToListAsync()).Single();

        await Assert.That(read.Local).IsEqualTo(Local);
        await Assert.That(await session.ReadingsOfLocal(Local).ToListAsync()).IsEmpty();
    }

    // Seconds since 1970 are a common way to store an instant, and are taken for a Julian day.
    [Test]
    [Arguments("at", "1706708700")]
    [Arguments("day", "'31/01/2024'")]
    [Arguments("day", "'2024-01-31 00:00:00'")]
    public async Task Some_values_cannot_be_read(string column, string stored)
    {
        await using var harness = await Create("amount, key, at, day, hour, local");
        await harness.ExecuteAsync($"INSERT INTO {Table} (id, {column}) VALUES (1, {stored})");
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(async () => await session.Reading(1).ToListAsync()).Throws<Exception>();
    }

    [Test]
    [Arguments("day", "2460341")]
    [Arguments("hour", "'13:45'")]
    [Arguments("hour", "'13:45:00.000000'")]
    public async Task A_Date_or_a_Time_of_another_format_is_read_and_not_found(
        string column,
        string stored
    )
    {
        await using var harness = await Create("amount, key, at, day, hour, local");
        await harness.ExecuteAsync($"INSERT INTO {Table} (id, {column}) VALUES (1, {stored})");
        await using var session = await harness.Factory.OpenSessionAsync();

        var read = (await session.Reading(1).ToListAsync()).Single();

        var found =
            column == "day"
                ? await session.ReadingsOfDay(Day).ToListAsync()
                : await session.ReadingsOfHour(Hour).ToListAsync();

        await Assert.That(column == "day" ? read.Day == Day : read.Hour == Hour).IsTrue();
        await Assert.That(found).IsEmpty();
    }

    [Test]
    public async Task A_Decimal_that_another_tool_stored_as_a_number_is_not_found_in_a_column_without_a_type()
    {
        await using var harness = await Create("amount, key, at, day, hour, local");
        await harness.ExecuteAsync($"INSERT INTO {Table} (id, amount) VALUES (1, 2), (2, '2.00')");
        await using var session = await harness.Factory.OpenSessionAsync();

        var found = await session.ReadingsOfAmount(2m).ToListAsync();

        await Assert.That(found.Select(x => x.Id)).IsEquivalentTo([2]);
    }

    [Test]
    [Arguments("NUMERIC")]
    [Arguments("REAL")]
    [Arguments("DECIMAL(20, 10)")]
    public async Task A_numeric_column_keeps_only_about_15_digits_of_a_Decimal(string type)
    {
        const string written = "1234567890.1234567891";

        await using var harness = await Create($"amount {type}, key, at, day, hour, local");
        await using var session = await harness.Factory.OpenSessionAsync();
        var amount = decimal.Parse(written, CultureInfo.InvariantCulture);

        await session.AddReading(1, amount, System.Guid.Parse(Guid), At, Day, Hour);
        var read = (await session.Reading(1).ToListAsync()).Single();

        await Assert
            .That(await harness.RowsAsync($"SELECT typeof(amount) FROM {Table}"))
            .IsEquivalentTo(["real"]);
        await Assert.That(read.Amount).IsNotEqualTo(amount);
        await Assert.That(Math.Round(read.Amount!.Value, 5)).IsEqualTo(Math.Round(amount, 5));
    }

    private static async Task<ProviderHarness> Create(string columns)
    {
        var harness = await ProviderHarness.CreateEmptyAsync("sqlite");
        await harness.ExecuteAsync($"CREATE TABLE {Table} (id INTEGER PRIMARY KEY, {columns})");

        return harness;
    }
}
