using System.Globalization;
using System.Text;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Edge;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What the guide lists under "Where The Databases Differ" for values that are written.</summary>
public sealed class DatabaseDifferenceConformanceTests
{
    [Test]
    public async Task PostgreSql_keeps_NaN()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddReading(1, "x", float.NaN, double.NaN, 0m);

        var reading = await Single(session);

        await Assert.That(float.IsNaN(reading.Single)).IsTrue();
        await Assert.That(double.IsNaN(reading.Wide)).IsTrue();
    }

    [Test]
    [Arguments(float.NaN, 0d)]
    [Arguments(0f, double.NaN)]
    public async Task Sqlite_refuses_NaN(float first, double second)
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.AddReading(1, "x", first, second, 0m))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task A_NUL_character_is_stored_by_Sqlite_and_refused_by_PostgreSql()
    {
        await using var postgres = await ProviderHarness.CreateAsync("postgres");
        await using var sqlite = await ProviderHarness.CreateAsync("sqlite");
        await using var refusing = await postgres.Factory.OpenSessionAsync();
        await using var storing = await sqlite.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await refusing.AddReading(1, "a\0b", 0f, 0d, 0m))
            .Throws<PostgresException>();

        await storing.AddReading(1, "a\0b", 0f, 0d, 0m);

        await Assert.That((await Single(storing)).Text).IsEqualTo("a\0b");
    }

    [Test]
    public async Task An_unpaired_surrogate_is_refused_by_PostgreSql_and_replaced_by_Sqlite()
    {
        const string Unpaired = "a\ud800b";

        await using var postgres = await ProviderHarness.CreateAsync("postgres");
        await using var sqlite = await ProviderHarness.CreateAsync("sqlite");
        await using var refusing = await postgres.Factory.OpenSessionAsync();
        await using var replacing = await sqlite.Factory.OpenSessionAsync();

        await UnencodableText.IsRefusedAsync<EncoderFallbackException>(async () =>
            await refusing.AddReading(1, Unpaired, 0f, 0d, 0m)
        );

        await replacing.AddReading(1, Unpaired, 0f, 0d, 0m);

        await Assert.That((await Single(replacing)).Text).IsEqualTo("a\ufffdb");
    }

    [Test]
    [Arguments("postgres", true)]
    [Arguments("sqlite", false)]
    public async Task The_sign_of_a_negative_zero_is_kept_by_PostgreSql_only(
        string provider,
        bool kept
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddReading(1, "x", -0f, -0d, 0m);

        var reading = await Single(session);

        await Assert.That(float.IsNegative(reading.Single)).IsEqualTo(kept);
        await Assert.That(double.IsNegative(reading.Wide)).IsEqualTo(kept);
    }

    [Test]
    [Arguments("postgres", "1.50", "1.50")]
    [Arguments("sqlite", "1.50", "1.5")]
    [Arguments("postgres", "100", "100")]
    [Arguments("sqlite", "100", "100.0")]
    public async Task The_scale_of_a_Decimal_is_kept_by_PostgreSql_only(
        string provider,
        string written,
        string read
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddReading(
            1,
            "x",
            0f,
            0d,
            decimal.Parse(written, CultureInfo.InvariantCulture)
        );

        var price = (await Single(session)).Price;

        await Assert.That(price.ToString(CultureInfo.InvariantCulture)).IsEqualTo(read);
    }

    private static async Task<Reading> Single(ISession session) =>
        (await session.Readings().ToListAsync()).Single();
}
