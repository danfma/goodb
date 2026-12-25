using Goodb.Providers.ConformanceTests.Schema.Authoring;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Each collection has the elements of the reference that its <c>owner:</c> names (034), on both databases.</summary>
public sealed class CollectionOwnerConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_references_to_one_entity_fill_two_collections(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddUser(1, "ana");
        await session.AddUser(2, "bia");
        await session.AddPost(10, 1, 2, "second");
        await session.AddPost(11, 2, 1, "first");
        await session.AddPost(12, 1, 1, "third");

        var authors = await session.Authors().ToListAsync();

        await Assert
            .That(authors[0].Written.Select(x => x.Id).Order().SequenceEqual([10, 12]))
            .IsTrue();
        await Assert.That(authors[0].Edited.Select(x => x.Id).SequenceEqual([11, 12])).IsTrue();
        await Assert.That(authors[1].Written.Select(x => x.Id).SequenceEqual([11])).IsTrue();
        await Assert.That(authors[1].Edited.Select(x => x.Id).SequenceEqual([10])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_inherited_collection_follows_its_owner(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddTeam(1);
        await session.AddTeam(2);
        await session.AddJob(10, 1, 2);
        await session.AddJob(11, 2, 1);

        var teams = await session.Teams().ToListAsync();

        await Assert.That(teams[0].Assigned.Select(x => x.Id).SequenceEqual([10])).IsTrue();
        await Assert.That(teams[1].Assigned.Select(x => x.Id).SequenceEqual([11])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_entity_that_contains_itself_is_read_by_each_reference(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddRoot(1, "root");
        await session.AddFolder(2, "b", 1, 1);
        await session.AddFolder(3, "a", 1, 2);

        var folders = await session.Folders().ToListAsync();

        await Assert.That(folders[0].Children.Select(x => x.Id).SequenceEqual([3, 2])).IsTrue();
        await Assert.That(folders[0].Successors.Select(x => x.Id).SequenceEqual([2])).IsTrue();
        await Assert.That(folders[1].Children.Count).IsEqualTo(0);
        await Assert.That(folders[1].Successors.Select(x => x.Id).SequenceEqual([3])).IsTrue();
    }
}
