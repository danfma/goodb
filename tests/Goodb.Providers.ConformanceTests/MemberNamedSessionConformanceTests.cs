using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Sittings;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 123: a write finds its rows by what is behind a member named <c>session</c>, which is no value of the session of a
/// module named as the row.
/// </summary>
public sealed class MemberNamedSessionConformanceTests
{
    [Test]
    public async Task A_delete_finds_its_rows_by_what_is_behind_the_member()
    {
        await AssertBothAsync(
            async session =>
                [
                    $"titled {await session.SittingDropTitled("a")}",
                    .. await PlacesAsync(session),
                    $"in hall {await session.SittingDropInHall(20)}",
                    .. await PlacesAsync(session),
                    $"untitled {await session.SittingDropUntitled()}",
                    .. await PlacesAsync(session),
                ],
            ["titled 1", "2  0", "3  0", "in hall 1", "3  0", "untitled 1"]
        );
    }

    [Test]
    public async Task An_update_reads_the_member_in_its_condition_and_in_what_it_writes()
    {
        await AssertBothAsync(
            async session =>
                [$"marked {await session.SittingMark("b", "seen")}", .. await PlacesAsync(session)],
            ["marked 1", "1  0", "2 seen 200", "3  0"]
        );
    }

    // The member is that of the row that is stored, and not of the one that the insert proposes.
    [Test]
    public async Task An_insert_that_meets_a_row_reads_the_member_of_that_row()
    {
        await AssertBothAsync(
            async session =>
            {
                await session.SittingPut(1, new SittingKey(300));
                await session.SittingPut(4, new SittingKey(300));

                return await PlacesAsync(session);
            },
            ["1  100", "2  0", "3  0", "4 new 0"]
        );
    }

    private static async Task AssertBothAsync(
        Func<ISession, Task<IReadOnlyList<string>>> act,
        string[] expected
    )
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.SittingAdd(1, 10, 100, "a", 1);
            await session.SittingAdd(2, 20, 200, "b", 2);
            await session.SittingAdd(3, 30, 300, null, 3);

            return await act(session);
        });

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    private static async Task<IReadOnlyList<string>> PlacesAsync(ISession session)
    {
        var places = await session.SittingPlaces().ToListAsync();

        return [.. places.Select(x => $"{x.Id} {x.Label} {x.Seen ?? 0}")];
    }
}
