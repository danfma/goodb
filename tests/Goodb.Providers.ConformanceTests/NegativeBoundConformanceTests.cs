using Goodb.Providers.ConformanceTests.Schema.Typed;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A constraint with negative arguments takes what is within them and refuses what is not, on both databases.</summary>
public sealed class NegativeBoundConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Negative_arguments_bound_the_values(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.InsertGauge(1, -5, -0.25, -1.25m, -2);

        await Assert
            .That(async () => await session.InsertGauge(2, -6, 0, -2m, -1))
            .ThrowsException();
        await Assert
            .That(async () => await session.InsertGauge(3, 0, 0, -2m, -1))
            .ThrowsException();
        await Assert
            .That(async () => await session.InsertGauge(4, -1, -0.5, -2m, -1))
            .ThrowsException();
        await Assert
            .That(async () => await session.InsertGauge(5, -1, 0, -1.2m, -1))
            .ThrowsException();
        await Assert
            .That(async () => await session.InsertGauge(6, -1, 0, -2m, -3))
            .ThrowsException();
    }
}
