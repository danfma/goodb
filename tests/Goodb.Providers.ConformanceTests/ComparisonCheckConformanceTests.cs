using Goodb.Providers.ConformanceTests.Schema.Comparisons;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A check accepts and refuses the same rows on both databases.</summary>
public sealed class ComparisonCheckConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_with_a_fraction_accepts_the_whole_numbers_it_names(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddTally(1, 1);
        await session.AddTally(3, 3);

        await Assert.That(async () => await session.AddTally(2, 2)).ThrowsException();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_check_of_two_literals_that_holds_accepts_a_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddFloor(1);
        await session.AddStep(1);
        await session.AddChoice(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_check_of_two_literals_that_does_not_hold_refuses_a_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(async () => await session.AddCeiling(1)).ThrowsException();
    }
}
