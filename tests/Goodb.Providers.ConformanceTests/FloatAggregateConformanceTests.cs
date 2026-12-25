using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Compare;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Sum and Average of <c>Float</c> (026), on every provider.</summary>
public sealed class FloatAggregateConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_sum_and_an_average_keep_their_fractions(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var values = new[] { 1.5f, 0.1f, 0.2f };

        for (var i = 0; i < values.Length; i++)
        {
            await Add(session, i + 1, values[i]);
        }

        var rows = await session.FloatAggregates(1).ToListAsync();

        await Assert.That(rows[0].Total).IsEqualTo(values.Sum());
        await Assert.That(rows[0].Mean).IsEqualTo(values.Average());
    }

    private static async Task Add(ISession session, int id, float value) =>
        await session.AddSample(
            id,
            1,
            1,
            1,
            1L,
            value,
            1d,
            1m,
            true,
            "a",
            'a',
            Guid.Empty,
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 1, 1),
            new DateOnly(2026, 1, 1),
            new TimeOnly(1, 0),
            "1"
        );
}
