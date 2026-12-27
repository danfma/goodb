using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Gauge;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A computed value written to a <c>Byte</c>, which is a <c>smallint</c> on PostgreSQL and so holds more than a
/// <c>Byte</c> does.
/// </summary>
public sealed class ByteRangeConformanceTests
{
    [Test]
    public async Task PostgreSql_keeps_every_result_from_0_to_255()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddGauge(1, 0);
        await session.AddGauge(2, 200);
        await session.SetSpare(2, 40);

        await session.RaiseGauge(1, 0);
        await session.RaiseGauge(2, 55);
        await session.RaiseSpare(1, 1);
        await session.RaiseSpare(2, 2);

        await Assert.That(await Stored(harness)).IsEquivalentTo(["1 0 ", "2 255 42"]);
    }

    [Test]
    [Arguments("raise past 255")]
    [Arguments("lower below 0")]
    [Arguments("add a member")]
    [Arguments("raise the spare")]
    [Arguments("upsert")]
    public async Task PostgreSql_refuses_a_result_outside_the_range_and_keeps_the_row(string write)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        var n = write == "lower below 0" ? (byte)0 : (byte)255;
        await session.AddGauge(1, n);
        await session.SetSpare(1, 255);

        var refused = await Assert.ThrowsAsync<PostgresException>(async () =>
            await Write(session, write)
        );

        await Assert.That(refused!.SqlState).IsEqualTo(PostgresErrorCodes.NumericValueOutOfRange);
        await Assert.That(await Stored(harness)).IsEquivalentTo([$"1 {n} 255"]);
    }

    // A table someone else made can hold, or be, more than the type: the statement still fails.
    [Test]
    [Arguments("smallint", "32767")]
    [Arguments("integer", "2147483000")]
    public async Task PostgreSql_refuses_a_result_beyond_the_column_type(
        string column,
        string stored
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddGauge(1, 1);
        await harness.ExecuteAsync($"ALTER TABLE gauge.gauge ALTER COLUMN n TYPE {column}");
        await harness.ExecuteAsync($"UPDATE gauge.gauge SET n = {stored}");

        var refused = await Assert.ThrowsAsync<PostgresException>(async () =>
            await session.RaiseGauge(1, 200)
        );

        await Assert.That(refused!.SqlState).IsEqualTo(PostgresErrorCodes.NumericValueOutOfRange);
    }

    [Test]
    public async Task Sqlite_stores_a_result_outside_the_range_and_reading_it_fails()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddGauge(1, 200);

        await session.RaiseGauge(1, 200);

        await Assert
            .That(await harness.RowsAsync("SELECT n FROM \"gauge.gauge\""))
            .IsEquivalentTo(["400"]);

        await Assert.ThrowsAsync<OverflowException>(async () =>
            await session.Gauges().ToListAsync()
        );
    }

    // The values a custom scalar allows are a check of the database, so a computed value cannot leave them.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_computed_value_outside_the_values_of_a_scalar_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddGauge(1, 1);

        await Assert.That(async () => await session.RaiseLevel(1, 1)).Throws<DbException>();
        await Assert.That(async () => await session.Regrade(1, false, 'c')).Throws<DbException>();

        var row = (await session.Gauges().ToListAsync()).Single();

        await Assert.That(row.Level).IsEqualTo((byte)3);
        await Assert.That(row.Grade).IsEqualTo('b');
    }

    private static async Task Write(ISession session, string write)
    {
        switch (write)
        {
            case "raise past 255":
                await session.RaiseGauge(1, 1);
                break;
            case "lower below 0":
                await session.LowerGauge(1);
                break;
            case "add a member":
                await session.AddSpareToGauge(1);
                break;
            case "raise the spare":
                await session.RaiseSpare(1, 1);
                break;
            default:
                await session.UpsertGauge(1, 1);
                break;
        }
    }

    private static Task<IReadOnlyList<string>> Stored(ProviderHarness harness) =>
        harness.RowsAsync("SELECT id, n, spare FROM gauge.gauge ORDER BY id");
}
