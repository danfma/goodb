using System.Data.Common;
using Goodb.Providers.ConformanceTests.Schema.Guards;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The conditions the build takes in a check hold on both databases, as does a literal over two lines.</summary>
public sealed class CheckConditionConformanceTests
{
    [Test]
    public async Task A_row_is_taken_or_refused_alike()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddGuarded(1, 5, "a\nb", true);
            var refused = new List<string>();

            foreach (var (id, n, s) in new[] { (2, 0, "c"), (3, 5, "a b") })
            {
                try
                {
                    await session.AddGuarded(id, n, s, true);
                }
                catch (DbException)
                {
                    refused.Add($"refused {id}");
                }
            }

            var rows = await session.GuardedIds().ToListAsync();

            return [.. refused, .. rows.Select(x => $"{x.Id} {x.S}")];
        });

        var expected = new[] { "refused 2", "refused 3", "1 a\nb" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }
}
