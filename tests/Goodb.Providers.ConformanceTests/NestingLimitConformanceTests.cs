using System.Linq;
using Goodb.Providers.ConformanceTests.Schema.Nesting;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What the generator reads at its nesting limits, both databases run.</summary>
public sealed class NestingLimitConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_longest_and_the_deepest_expressions_run(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddProbe(id: 1, n: 3, price: 1.5m, name: " a ");

        var byCondition = await session.ProbesByLongCondition().ToListAsync();
        var byParentheses = await session.ProbesByDeepParentheses().ToListAsync();
        var sums = await session.LongSums(1500).ToListAsync();
        var texts = await session.LongText().ToListAsync();

        await Assert.That(byCondition.Count).IsEqualTo(1);
        await Assert.That(byParentheses.Count).IsEqualTo(1);
        await Assert.That(sums.Single().Whole).IsEqualTo(1500);
        await Assert.That(sums.Single().Exact).IsEqualTo(750m);
        await Assert.That(texts.Single().Trimmed).IsEqualTo("a");
        await Assert.That(texts.Single().Joined.Length).IsEqualTo(1500);
    }
}
