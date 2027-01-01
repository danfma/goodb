using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Tallies;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>An aggregate over a query in the <c>set</c> of an update (112): what every row is given.</summary>
public sealed class MutationAggregateConformanceTests
{
    private static readonly DateTime Morning = new(2026, 1, 2, 8, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Evening = Morning.AddHours(12);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_last_moment_of_the_entries_of_one_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.CloseAccount(1)).IsEqualTo(1);
        await Assert.That(await session.CloseAccount(3)).IsEqualTo(1);
        var left = await session.AccountsLeft();

        await Assert.That(left[0].ClosedAt).IsEqualTo(Evening);
        await Assert.That(left[1].ClosedAt).IsNull();
        await Assert.That(left[2].ClosedAt).IsNull();

        await Assert.That(await session.FillClosed(1)).IsEqualTo(3);
        left = await session.AccountsLeft();

        await Assert.That(left[0].ClosedAt).IsEqualTo(Evening);
        await Assert.That(left[1].ClosedAt).IsEqualTo(Morning);
        await Assert.That(left[2].ClosedAt).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_aggregate_gives_what_it_gives_in_a_query(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.Tally(1)).IsEqualTo(3);

        var told = (await session.AccountsLeft()).Select(x =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"{x.Id} {x.Entries} {x.Balance} {x.Price:0.00} {x.Peak} {x.Settled} {x.Label}"
            )
        );

        await Assert
            .That(string.Join(", ", told))
            .IsEqualTo(
                "1 2 15 3.75 2.5 False a, 2 1 24 0.10 4 True c, 3 0 30 0.00  False empty, 4 0 5 1.00  False none"
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_query_sees_its_own_table_as_it_was_before(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.Level(1)).IsEqualTo(3);
        await Assert.That(await BalancesAsync(session)).IsEqualTo("60, 60, 60, 5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task So_does_one_that_reads_the_table_through_a_view(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.LevelByView(1)).IsEqualTo(3);
        await Assert.That(await BalancesAsync(session)).IsEqualTo("60, 60, 60, 5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_was_written_is_returned(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);
        var told = await session.LevelAndTell(1);

        await Assert.That(told.Select(x => x.Balance)).IsEquivalentTo([60, 60, 60]);
        await Assert.That(await BalancesAsync(session)).IsEqualTo("60, 60, 60, 5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_bounded_update_gives_it_to_the_rows_that_it_chose(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.LevelLargest(1, 2)).IsEqualTo(2);
        await Assert.That(await BalancesAsync(session)).IsEqualTo("10, 60, 60, 5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Beside_a_query_in_the_where(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.LevelWithEntries(1)).IsEqualTo(2);
        await Assert.That(await BalancesAsync(session)).IsEqualTo("60, 60, 30, 5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_the_row_refers_to_is_read_inside_the_query(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        // The account 2 has no region.
        await Assert.That(await session.Weigh(1)).IsEqualTo(3);
        await Assert.That(await BalancesAsync(session)).IsEqualTo("15, 4, 0, 5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_that_selects_a_member_of_the_row_is_still_one_of_its_own(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.Multiply(1)).IsEqualTo(3);
        await Assert.That(await BalancesAsync(session)).IsEqualTo("20, 20, 0, 5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_negative_page_inside_is_refused_before_anything_is_written(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert
            .That(async () => await session.TallyLargest(1, -1))
            .Throws<ArgumentOutOfRangeException>();

        await Assert.That(await BalancesAsync(session)).IsEqualTo("10, 20, 30, 5");
        await Assert.That(await session.TallyLargest(1, 1)).IsEqualTo(1);
        await Assert.That(await BalancesAsync(session)).IsEqualTo("3, 20, 30, 5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_command_before_is_seen_and_a_collection_is_written_beside(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.AddAndTally(9, 1, Morning)).IsEqualTo(1);

        await Assert
            .That(await session.TagAndTally(2, new HashSet<string> { "x", "y" }))
            .IsEqualTo(1);

        var left = await session.AccountsLeft();

        await Assert.That(left.Select(x => x.Entries)).IsEquivalentTo([3, 1, 0, 0]);
        await Assert.That((await session.TagsOf(2)).Single().Held).IsEqualTo(2);
    }

    // PostgreSQL would round it to the two places of the column.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_decimal_that_the_column_would_round_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(async () => await session.PriceBy(1, 1.239m)).Throws<ArgumentException>();

        await Assert
            .That(async () => await session.PriceAtLeast(1, 9.999m))
            .Throws<ArgumentException>();

        await Assert
            .That(async () => await session.PriceOfPage(1, 9.999m))
            .Throws<ArgumentException>();

        await Assert
            .That(async () => await session.PriceOfLet(1, 9.999m))
            .Throws<ArgumentException>();

        await Assert
            .That(async () => await session.PriceOfChoice(1, 9.999m))
            .Throws<ArgumentException>();

        await Assert
            .That(async () => await session.PriceOfGroups(1, 9.999m))
            .Throws<ArgumentException>();

        await Assert.That((await session.AccountsLeft())[0].Price).IsEqualTo(1m);
        await Assert.That(await session.PriceUnder(1, 2.499m)).IsEqualTo(1);
        await Assert.That((await session.AccountsLeft())[0].Price).IsEqualTo(1.25m);
        await Assert.That(await session.PriceOfLet(1, 2.75m)).IsEqualTo(1);
        await Assert.That((await session.AccountsLeft())[0].Price).IsEqualTo(2.75m);
        await Assert.That(await session.PriceBy(1, 1.23m)).IsEqualTo(1);
        await Assert.That((await session.AccountsLeft())[0].Price).IsEqualTo(1.23m);
        await Assert.That(await session.PriceAtLeast(1, 2m)).IsEqualTo(1);
        await Assert.That((await session.AccountsLeft())[0].Price).IsEqualTo(2m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_the_where_joined_is_joined_again_inside(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.CountOfRegion(3)).IsEqualTo(2);
        await Assert.That(await BalancesAsync(session)).IsEqualTo("3, 20, 3, 5");
    }

    // Of owner 1: account 1 has the entries 1 and 2, account 2 the entry 3, and account 3 none. Account 4 is of owner 2.
    private static async Task<ISession> SeededAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();

        await session.AddRegion(1, 3);
        await session.AddAccount(1, 1, 1, 10);
        await session.AddAccount(2, 1, null, 20);
        await session.AddAccount(3, 1, 1, 30);
        await session.AddAccount(4, 2, 1, 5);
        await session.AddEntry(1, 1, 2, 1.25m, "b", true, Evening);
        await session.AddEntry(2, 1, 3, 2.50m, "a", false, Morning);
        await session.AddEntry(3, 2, 4, 0.10m, "c", true, Morning);

        return session;
    }

    private static async Task<string> BalancesAsync(ISession session) =>
        string.Join(", ", (await session.AccountsLeft()).Select(x => x.Balance));
}
