using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Quoting;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Queries in parentheses, <c>let</c>, joins and aggregates (026) over a <c>List</c> and a <c>Map</c> (030), on both
/// databases.
/// </summary>
public sealed class CollectionQueryConformanceTests
{
    private const int Size = 3;

    // Out of order, with ties in every member that orders a list.
    private static readonly Line[] Lines =
    [
        new(17, 5, 1, 2.50m, "b"),
        new(11, 2, 2, 10m, "a"),
        new(15, 1, 1, 2.50m, "a"),
        new(12, 4, 2, 0.50m, "b"),
        new(16, 3, 3, 10m, "b"),
        new(13, 6, 1, 0.50m, "a"),
        new(14, 0, 2, 100m, "b"),
    ];

    private static IOrderedEnumerable<Line> InOrder => Lines.OrderBy(x => x.Position);

    private static IOrderedEnumerable<Line> ByRank =>
        Lines.OrderByDescending(x => x.Rank).ThenBy(x => x.Position);

    private static IOrderedEnumerable<Line> ByWeight =>
        Lines.OrderBy(x => x.Weight).ThenBy(x => x.Id);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_reads_a_list_in_its_order_which_its_keys_go_before(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var picks = await Single(session.QuotePicks(1, Size));

        await AssertSame(picks.Plain, InOrder.Select(x => x.Id));
        await AssertSame(picks.Declared, ByRank.Select(x => x.Id));

        // A sort in C# is stable: rows with one key stay as the list has them.
        await AssertSame(
            picks.Tied,
            ByRank.OrderBy(x => x.Title, StringComparer.Ordinal).Select(x => x.Id)
        );
        await AssertSame(picks.Reversed, Lines.OrderByDescending(x => x.Id).Select(x => x.Id));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_page_inside_a_list_is_chosen_in_its_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var picks = await Single(session.QuotePicks(1, Size));

        await AssertSame(picks.Heaviest, ByWeight.Take(Size).Select(x => x.Id));
        await AssertSame(
            picks.Skipped.Select(x => x.Id),
            ByWeight.Skip(Size).Take(Size).Select(x => x.Id)
        );
        await AssertSame(
            picks.Large,
            ByWeight.Take(Size).Where(x => x.Position > 0).Select(x => x.Id)
        );
        await AssertSame(picks.Shaped.Select(x => x.Id), ByWeight.Select(x => x.Id));
        await AssertSame(picks.Twice.Select(x => x.Id), ByWeight.Select(x => x.Id));
        await AssertSame(
            picks.Twice.Select(x => x.Again),
            ByWeight.Select(x => (x.Weight * 2) + 1)
        );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Distinct_values_of_a_list_are_ordered_by_what_they_are(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var picks = await Single(session.QuotePicks(1, 2));

        await AssertSame(picks.Ranks, [1, 2, 3]);
        await AssertSame(picks.RanksDown, [3, 2]);
        await AssertSame(picks.Discounts.Order(), [3.5m, 7m, 20m]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Aggregates_read_a_list_and_a_map(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var figures = await Single(session.QuoteFigures(1));

        await Assert.That(figures.Count).IsEqualTo(Lines.Length);
        await Assert.That(figures.Heavy).IsEqualTo(5);
        await Assert.That(figures.Total).IsEqualTo(126m);
        await Assert.That(figures.Top).IsEqualTo(6);
        await Assert.That(figures.Positive).IsFalse();
        await Assert.That(figures.Any).IsTrue();
        await Assert.That(figures.Paid).IsEqualTo(30.5m);
        await Assert.That(figures.Codes).IsEqualTo(3);
        await Assert.That(figures.CheapTotal).IsEqualTo(10.5m);
        await Assert.That(figures.FirstTwo).IsEqualTo(1m);
        await Assert.That(figures.Kinds).IsEqualTo(3);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shape_with_a_list_and_a_map_is_kept_under_let_and_when(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var all = await session.QuotesWithLines().ToListAsync();
        var one = await session.QuotesWithLines("customer 2").ToListAsync();

        await AssertSame(all.Select(x => x.Id), [2L, 1L]);
        await AssertSame(all[1].Lines.Select(x => x.Id), InOrder.Select(x => x.Id));
        await AssertSame(one.Select(x => x.Id), [2L]);
        await AssertSame(one[0].Lines.Select(x => x.Id), [22L, 21L]);
        await Assert.That(all[1].Discounts.Count).IsEqualTo(3);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_of_a_joined_row_keeps_its_order_and_is_empty_without_the_row(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var pairs = await session.QuotePairs(10).ToListAsync();

        await AssertSame(pairs.Select(x => x.Id), [1L, 2L, 3L]);
        await AssertSame(pairs[0].Mine, InOrder.Select(x => x.Id));
        await AssertSame(pairs[0].Theirs, [22L, 21L]);
        await AssertSame(pairs[1].Theirs, []);
        await AssertSame(pairs[2].Theirs, []);
        await AssertSame(pairs.Select(x => x.TheirCount), [2, 0, 0]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_join_that_repeats_the_elements_keeps_each_row_whole(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);
        await session.CreateProduct(1, "one");
        await session.CreateProduct(2, "two");

        var crossed = await Single(session.QuoteCrossed(1));

        await AssertSame(
            crossed.Pairs.Select(x => x.Id),
            InOrder.SelectMany(x => new[] { x.Id, x.Id })
        );

        await AssertSame(
            crossed.Pairs.Select(x => $"{x.Id} {x.Position} {x.Name}").Order(),
            Lines
                .SelectMany(x => new[] { $"{x.Id} {x.Position} one", $"{x.Id} {x.Position} two" })
                .Order()
        );
    }

    private static async Task SeedAsync(ISession session)
    {
        await session.CreateQuote(1, "customer 1");
        await session.CreateQuote(2, "customer 2");
        await session.CreateQuote(3, "customer 3");

        foreach (var line in Lines)
        {
            await session.CreateLine(line.Id, 1, line.Position, line.Rank, line.Weight, line.Title);
        }

        await session.CreateLine(21, 2, 2, 1, 1m, "c");
        await session.CreateLine(22, 2, 1, 1, 1m, "d");

        foreach (var (id, amount) in new[] { (31L, 20m), (32L, 3.5m), (33L, 7m) })
        {
            await session.CreateDiscount(
                id,
                1,
                $"code {id}",
                (int)id,
                new DateOnly(2026, 1, (int)id - 30),
                new DateTime(2026, 1, 1, 0, 0, (int)id, DateTimeKind.Utc),
                Guid.NewGuid(),
                id,
                (char)('a' + id - 31),
                amount
            );
        }
    }

    private static async Task<T> Single<T>(IAsyncEnumerable<T> rows) =>
        (await rows.ToListAsync()).Single();

    private static async Task AssertSame<T>(IEnumerable<T> actual, IEnumerable<T> expected) =>
        await Assert.That(Written(actual)).IsEqualTo(Written(expected));

    // A Decimal keeps the scale it was computed with, which says nothing about its value.
    private static string Written<T>(IEnumerable<T> values) =>
        string.Join(
            ",",
            values.Select(x =>
                x is decimal number
                    ? number.ToString("G29", CultureInfo.InvariantCulture)
                    : x?.ToString()
            )
        );

    private sealed record Line(long Id, int Position, int Rank, decimal Weight, string Title);
}
