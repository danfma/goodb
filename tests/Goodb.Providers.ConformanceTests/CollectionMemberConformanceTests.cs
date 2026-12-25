using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Authoring;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>One member of the elements instead of an object for each (034), on both databases.</summary>
public sealed class CollectionMemberConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_is_read_below_a_reference(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddUser(1, "ana");
        await session.AddUser(2, "bia");
        await session.AddPost(10, 1, 2, "b");
        await session.AddPost(11, 1, 1, "a");

        var posts = await session.WriterTitles().ToListAsync();

        await Assert.That(posts[0].Writer.Written.SetEquals([10, 11])).IsTrue();
        await Assert.That(posts[0].Writer.Edited.SequenceEqual(["a"])).IsTrue();
        await Assert.That(posts[0].Editor!.Written.Count).IsEqualTo(0);
        await Assert.That(posts[1].Editor!.Written.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_set_of_its_key_and_the_id_of_a_reference(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddUser(1, "ana");
        await session.AddUser(2, "bia");
        await session.AddPost(10, 1, 2, "b");
        await session.AddPost(11, 2, 1, "a");
        await session.AddPost(12, 1, 1, "c");

        var authors = await session.AuthorIds().ToListAsync();

        await Assert.That(authors[0].Written.SetEquals([10, 12])).IsTrue();
        await Assert.That(authors[0].Edited.SequenceEqual([1, 1])).IsTrue();
        await Assert.That(authors[1].Edited.SequenceEqual([2])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Maps_lists_and_bags_give_the_values_and_the_missing_ones(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await CreateShelf(session);

        var shelves = await session.ShelfNotes().ToListAsync();
        var shelf = shelves[0];

        await Assert.That(shelf.Notes["a"]).IsEqualTo("first");
        await Assert.That(shelf.Notes["b"]).IsNull();
        await Assert.That(shelf.Texts.SequenceEqual(["first", null])).IsTrue();
        await Assert.That(shelf.Marks.Count).IsEqualTo(2);
        await Assert.That(shelves[1].Notes.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_set_of_the_member_that_key_names(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await CreateShelf(session);

        var shelf = (await session.ShelfValues().ToListAsync())[0];

        await Assert.That(shelf.Labels.SetEquals(["a", "b"])).IsTrue();
        await Assert.That(shelf.Slots.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_map_and_its_missing_values_are_read_below_a_reference(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await CreateShelf(session);

        var labels = await session.LabelShelves().ToListAsync();

        await Assert.That(labels[0].Shelf.Notes["a"]).IsEqualTo("first");
        await Assert.That(labels[0].Shelf.Notes["b"]).IsNull();
        await Assert.That(labels[1].Shelf.Texts.SequenceEqual(["first", null])).IsTrue();
    }

    private static async Task CreateShelf(ISession session)
    {
        await session.AddShelf(1);
        await session.AddShelf(2);
        await session.AddLabel(2, 1, "b", "two");
        await session.AddLabel(1, 1, "a", "one");
        await session.NoteLabel(1, "first");
    }
}
