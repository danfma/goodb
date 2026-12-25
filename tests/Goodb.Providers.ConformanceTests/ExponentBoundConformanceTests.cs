using Goodb.Providers.ConformanceTests.Schema.Bounds;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A number with an exponent bounds a member as it does written out, on both databases.</summary>
public sealed class ExponentBoundConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Arguments_with_an_exponent_bound_the_values(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddReading(1, -1500, 1000, 150m, -0.002f);
        await session.AddReading(2, 1000, -5, -5m, 99f);

        await Assert
            .That(async () => await session.AddReading(3, -1501, 0, 0m, 0f))
            .ThrowsException();

        await Assert
            .That(async () => await session.AddReading(4, 1001, 0, 0m, 0f))
            .ThrowsException();

        await Assert
            .That(async () => await session.AddReading(5, 0, 1001, 0m, 0f))
            .ThrowsException();

        await Assert
            .That(async () => await session.AddReading(6, 0, 0, 150.01m, 0f))
            .ThrowsException();

        await Assert
            .That(async () => await session.AddReading(7, 0, 0, 0m, -0.003f))
            .ThrowsException();

        await Assert
            .That(async () => await session.AddReading(8, 0, 0, 0m, 100f))
            .ThrowsException();
    }
}
