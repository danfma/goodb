using Goodb.Providers.ConformanceTests.Schema.Authoring;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A <c>Set</c> read from a database compares its elements by their key (034), on both databases.</summary>
public sealed class CollectionSetConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Elements_of_one_text_are_told_apart_by_their_key(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShelf(1);
        await session.AddShelf(2);
        await session.AddLabel(1, 1, "a", "same");
        await session.AddLabel(2, 1, "b", "same");
        await session.AddSlot(1, 7, "same");
        await session.AddSlot(1, 8, "same");

        var shelves = await session.Shelves().ToListAsync();
        var labels = shelves[0].Labels;
        var slots = shelves[0].Slots;

        await Assert.That(labels.Count).IsEqualTo(2);
        await Assert.That(labels.Contains(labels.First() with { Text = "other" })).IsTrue();
        await Assert.That(labels.Contains(labels.First() with { Code = "c" })).IsFalse();
        await Assert.That(slots.Count).IsEqualTo(2);
        await Assert.That(slots.Contains(slots.First() with { Text = "other" })).IsTrue();
        await Assert.That(slots.Contains(slots.First() with { Number = 9 })).IsFalse();
        await Assert.That(shelves[1].Labels.Count).IsEqualTo(0);
        await Assert.That(shelves[1].Slots.SetEquals([])).IsTrue();
    }

    // As a database that was not created from the schema (027) may be: without the unique constraint of the key.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_rows_of_one_key_are_both_read(string provider)
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync(provider);
        var shelf = provider == "postgres" ? "authoring.shelf" : "\"authoring.shelf\"";
        var label = provider == "postgres" ? "authoring.label" : "\"authoring.label\"";
        var slot = provider == "postgres" ? "authoring.slot" : "\"authoring.slot\"";

        if (provider == "postgres")
        {
            await harness.ExecuteAsync("CREATE SCHEMA authoring");
        }

        await harness.ExecuteAsync($"CREATE TABLE {shelf} (id integer PRIMARY KEY)");
        await harness.ExecuteAsync(
            $"CREATE TABLE {label} (id integer PRIMARY KEY, shelf_id integer NOT NULL, code text NOT NULL, text text NOT NULL, note text)"
        );
        await harness.ExecuteAsync(
            $"CREATE TABLE {slot} (shelf_id integer NOT NULL, number integer NOT NULL, text text NOT NULL)"
        );
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShelf(1);
        await session.AddLabel(1, 1, "a", "first");
        await session.AddLabel(2, 1, "a", "second");

        var labels = (await session.Shelves().ToListAsync()).Single().Labels;

        await Assert.That(labels.Count).IsEqualTo(2);
        await Assert
            .That(labels.Select(x => x.Text).Order().SequenceEqual(["first", "second"]))
            .IsTrue();
        await Assert.That(labels.SetEquals([labels.First()])).IsTrue();
    }
}
