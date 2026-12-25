using System.Globalization;
using Goodb.Providers.ConformanceTests.Schema.Typed;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Parameters named like the locals of the generated code, and like C# keywords, carry their own values.</summary>
public sealed class NamedLikeLocalsConformanceTests
{
    [Test]
    public async Task Each_parameter_reaches_the_database_with_its_own_value()
    {
        var id = Guid.Parse("77777777-2222-3333-4444-555555555555");

        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.InsertNamedLikeLocals(id, "before", 41, 42L);
            var updated = await session.UpdateNamedLikeKeywords(@default: id, @class: "after");

            var read = (
                await session.NamedLikeLocals("after", 41, 42L, cancellationToken: id).ToListAsync()
            ).Single();

            return
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{updated} {read.Id} {read.Text} {read.Whole} {read.Big} {read.Code}"
                ),
            ];
        });

        var expected = new[] { $"1 {id} after 41 42 {id}" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }
}
