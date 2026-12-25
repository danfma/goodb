using Goodb.Providers.ConformanceTests.Schema.Composition;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>035: what entities take from traits, written with aliases, on both databases.</summary>
public sealed class CompositionConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_members_of_traits_are_columns_of_the_entity(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var publisher = Guid.NewGuid();
        var title = Guid.NewGuid();

        await session.AddPublisher(publisher, "North", "press", 12.50m);
        await session.AddTitle(title, publisher, "en-GB", "first");

        var read = await Single(session.Publisher(publisher));

        await Assert.That(read.Name).IsEqualTo("North");
        await Assert.That(read.Label).IsEqualTo("press");
        await Assert.That(read.Balance).IsEqualTo(12.50m);
        await Assert.That(read.Version).IsEqualTo(0);
        await Assert.That(read.Titles.Keys).IsEquivalentTo(["en-GB"]);
        await Assert.That(read.Titles["en-GB"].Id).IsEqualTo(title);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_version_that_a_trait_declares_protects_the_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var publisher = Guid.NewGuid();
        await session.AddPublisher(publisher, "North", "press", 1m);

        var first = await session.RenamePublisher(publisher, 0, "South");
        var read = await Single(session.Publisher(publisher));

        await Assert.That(first).IsEqualTo(1);
        await Assert.That(read.Version).IsEqualTo(1);
        await Assert.That(await session.RenamePublisher(publisher, 0, "East")).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_constraints_of_a_trait_hold_in_each_table(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var publisher = Guid.NewGuid();
        await session.AddPublisher(publisher, "North", "press", 1m);

        // @max_length of the member of the trait, in both tables; @max_length of the scalar behind the alias.
        await Assert
            .That(async () =>
                await session.AddPublisher(Guid.NewGuid(), "x", new string('x', 21), 1m)
            )
            .Throws<Exception>();
        await Assert
            .That(async () =>
                await session.AddTitle(Guid.NewGuid(), publisher, "en", new string('x', 21))
            )
            .Throws<Exception>();
        await Assert
            .That(async () => await session.AddTitle(Guid.NewGuid(), publisher, "too-long", "ok"))
            .Throws<Exception>();
    }

    private static async Task<T> Single<T>(IAsyncEnumerable<T> rows)
    {
        var read = new List<T>();

        await foreach (var row in rows)
        {
            read.Add(row);
        }

        return read.Single();
    }
}
