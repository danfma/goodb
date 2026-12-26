using Goodb.Providers.ConformanceTests.Schema.Stash;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Cases of collections of values (037) that a review of the code found.</summary>
public sealed class ValueCollectionReviewConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_collection_through_an_absent_reference_inside_a_list_is_null(
        string provider
    )
    {
        await using var harness = await WithCrate(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.TagCrate(1, "b");
        await harness.ExecuteAsync(
            provider == "postgres"
                ? "INSERT INTO stash.note (id, crate_id) VALUES (1, NULL), (2, 1)"
                : "INSERT INTO \"stash.note\" (id, crate_id) VALUES (1, NULL), (2, 1)"
        );

        var shelf = (await session.ShelfNotes(1).ToListAsync()).Single();

        await Assert.That(shelf.Notes[0].T is null).IsTrue();
        await Assert.That(shelf.Notes[0].I is null).IsTrue();
        await Assert.That(shelf.Notes[0].M is null).IsTrue();
        await Assert.That(shelf.Notes[1].T!.Single()).IsEqualTo("b");
        await Assert.That(shelf.Notes[1].I!.Count).IsEqualTo(0);
        await Assert.That(shelf.Notes[1].M!.Count).IsEqualTo(0);
    }

    // The column keeps a time to the microsecond, and a set holds each value once.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_times_of_one_microsecond_are_one_item_of_a_set(string provider)
    {
        await using var harness = await WithCrate(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var ten = new TimeOnly(10, 0);
        var twice = new HashSet<TimeOnly> { ten, ten.Add(TimeSpan.FromTicks(1)) };

        await session.ReplaceAlarms(1, twice);
        var replaced = (await session.Crate(1).ToListAsync()).Single().Alarms.Count;
        await session.ReplaceAlarms(1, new HashSet<TimeOnly>());
        await session.AddAlarms(1, twice);
        var added = (await session.Crate(1).ToListAsync()).Single().Alarms.Count;

        await Assert.That(replaced).IsEqualTo(1);
        await Assert.That(added).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_of_a_bool_is_sought_by_a_constant(string provider)
    {
        await using var harness = await WithCrate(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Assert.That((await session.CratesFlagKeyed().ToListAsync()).Count).IsEqualTo(0);

        await session.AnswerCrate(1);

        var found = (await session.CratesFlagKeyed().ToListAsync()).Single();

        await Assert.That(found.Answers[true]).IsEqualTo("yes");
    }

    private static async Task<ProviderHarness> WithCrate(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShelf(1);
        await session.AddCrate(1, 1);

        return harness;
    }
}
