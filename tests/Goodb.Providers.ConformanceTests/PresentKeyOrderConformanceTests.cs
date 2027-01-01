using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.PresentKeys;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// #441: PostgreSQL is not told where a missing value goes when the conditions leave none. The rows and their order are
/// those of C# on both databases, above all where a condition only seems to leave them out.
/// </summary>
public sealed class PresentKeyOrderConformanceTests
{
    private static readonly DateTime First = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Since = First.AddDays(3);

    private static readonly StoredShop[] Shops =
    [
        new(1, First),
        new(2, null),
        new(3, First.AddDays(1)),
        new(4, null),
    ];

    // Every shop, and none, has items with and without each member. Dates are the same for some of them. Shop 4 has no item.
    private static readonly StoredItem[] Items =
    [
        .. Enumerable
            .Range(1, 60)
            .Select(i => new StoredItem(
                i,
                i % 4 == 0 ? null : i % 4,
                i % 3 == 0 ? null : First.AddDays(i * 7 % 10),
                i % 5 == 0 ? null : First.AddDays(i * 3 % 11),
                i % 7 == 0 ? null : i * 5 % 9,
                i % 2 == 0
            )),
    ];

    [Test]
    public async Task A_comparison_of_every_row_keeps_the_rows_and_their_order() =>
        await AssertSameAsync(
            async session => await session.Newest(1, Since),
            Items
                .Where(x => x.Shop == 1 && x.PublishedAt >= Since)
                .OrderByDescending(x => x.PublishedAt)
                .ThenByDescending(x => x.Id)
                .Take(4)
        );

    [Test]
    public async Task A_check_that_it_is_there_keeps_them_too() =>
        await AssertSameAsync(
            async session => await session.NextFailed(Since),
            Items.Where(x => x.FailedAt < Since).OrderBy(x => x.FailedAt).ThenBy(x => x.Id).Take(1)
        );

    [Test]
    public async Task A_comparison_with_a_wider_number_keeps_them_too() =>
        await AssertSameAsync(
            async session => await session.RankedOver(2),
            Items.Where(x => x.Rank > 2).OrderByDescending(x => x.Rank).ThenBy(x => x.Id)
        );

    // Unlike '!=' of C#, which a missing value meets.
    [Test]
    public async Task A_comparison_by_what_it_is_not_keeps_them_too() =>
        await AssertSameAsync(
            async session => await session.RankedOtherThan(3),
            Items
                .Where(x => x.Rank is not null && x.Rank != 3)
                .OrderByDescending(x => x.Rank)
                .ThenBy(x => x.Id)
        );

    [Test]
    public async Task A_search_in_a_list_keeps_them_too()
    {
        await AssertSameAsync(
            async session => await session.RankedIn([1, 3, 5]),
            Items.Where(x => x.Rank is 1 or 3 or 5).OrderByDescending(x => x.Rank).ThenBy(x => x.Id)
        );

        await AssertSameAsync(
            async session => await session.RankedInWritten(),
            Items.Where(x => x.Rank is 1 or 3 or 5).OrderBy(x => x.Rank).ThenBy(x => x.Id)
        );
    }

    [Test]
    public async Task A_list_of_nothing_that_it_is_not_in_lets_them_pass()
    {
        var expected = Items.OrderByDescending(x => x.Rank).ThenBy(x => x.Id).ToList();

        await Assert.That(expected[^1].Rank).IsNull();
        await AssertSameAsync(async session => await session.RankedNotIn([]), expected);
    }

    [Test]
    public async Task A_member_behind_a_reference_keeps_them_too() =>
        await AssertSameAsync(
            async session => await session.OfShopsOpened(),
            Items
                .Where(x => OpenedAt(x.Shop) is not null)
                .OrderBy(x => OpenedAt(x.Shop))
                .ThenBy(x => x.Id)
        );

    [Test]
    public async Task Without_a_condition_the_missing_ones_are_last_when_descending() =>
        await AssertSameAsync(
            async session => await session.NewestOfAll(1),
            Items
                .Where(x => x.Shop == 1)
                .OrderByDescending(x => x.PublishedAt)
                .ThenByDescending(x => x.Id)
                .Take(4)
        );

    [Test]
    public async Task One_side_of_an_or_lets_them_pass()
    {
        var expected = WithMissing(
            Items
                .Where(x => x.PublishedAt >= Since || x.IsHidden)
                .OrderByDescending(x => x.PublishedAt)
                .ThenBy(x => x.Id)
        );

        await AssertSameAsync(async session => await session.SinceOrHidden(Since), expected);
        await AssertSameAsync(
            async session => await session.SinceOrWhereHidden(Since, true),
            expected
        );
    }

    [Test]
    public async Task A_negation_lets_them_pass() =>
        await AssertSameAsync(
            async session => await session.NotPublishedAndHidden(),
            WithMissing(
                Items
                    .Where(x => !(x.PublishedAt is not null && x.IsHidden))
                    .OrderBy(x => x.PublishedAt)
                    .ThenBy(x => x.Id)
            )
        );

    [Test]
    public async Task A_when_that_is_off_lets_them_pass()
    {
        await AssertSameAsync(
            async session => await session.SinceIf(null),
            WithMissing(Items.OrderByDescending(x => x.PublishedAt).ThenBy(x => x.Id))
        );

        await AssertSameAsync(
            async session => await session.SinceIf(Since),
            Items
                .Where(x => x.PublishedAt >= Since)
                .OrderByDescending(x => x.PublishedAt)
                .ThenBy(x => x.Id)
        );
    }

    // A shop whose items are all too old is there without one.
    [Test]
    public async Task The_condition_of_a_left_join_lets_them_pass()
    {
        var late = First.AddDays(9);

        var expected = Shops
            .SelectMany(shop =>
                Items
                    .Where(x => x.Shop == shop.Id && x.PublishedAt >= late)
                    .Cast<StoredItem?>()
                    .DefaultIfEmpty()
                    .Select(item => (Shop: shop.Id, Item: item))
            )
            .OrderByDescending(x => x.Item?.PublishedAt)
            .ThenBy(x => x.Shop)
            .ThenBy(x => x.Item?.Id)
            .ToList();

        await Assert.That(expected[^1].Item).IsNull();

        await AssertSameAsync(
            async session =>
                [.. (await session.ShopsWithSince(late)).Select(x => $"{x.Id} {x.Item}")],
            [.. expected.Select(x => $"{x.Shop} {x.Item?.Id}")]
        );
    }

    [Test]
    public async Task A_where_over_the_row_of_a_left_join_leaves_them_out() =>
        await AssertSameAsync(
            async session =>
                [.. (await session.ShopsWithPublished()).Select(x => $"{x.Id} {x.Item}")],
            [
                .. Items
                    .Where(x => x.Shop is not null && x.PublishedAt is not null)
                    .OrderByDescending(x => x.PublishedAt)
                    .ThenBy(x => x.Shop)
                    .ThenBy(x => x.Id)
                    .Select(x => $"{x.Shop} {x.Id}"),
            ]
        );

    [Test]
    public async Task A_condition_over_an_expression_lets_them_pass() =>
        await AssertSameAsync(
            async session => await session.SinceOrElse(Since, Since),
            WithMissing(
                Items
                    .Where(x => (x.PublishedAt ?? Since) >= Since)
                    .OrderBy(x => x.PublishedAt)
                    .ThenBy(x => x.Id)
            )
        );

    [Test]
    public async Task A_condition_over_another_member_lets_them_pass() =>
        await AssertSameAsync(
            async session => await session.RankedByDate(3),
            WithMissing(
                Items
                    .Where(x => x.Rank >= 3)
                    .OrderByDescending(x => x.PublishedAt)
                    .ThenBy(x => x.Id)
            )
        );

    [Test]
    public async Task The_first_rows_of_each_key_are_the_same()
    {
        var published = Items
            .Where(x => x.PublishedAt >= Since)
            .OrderByDescending(x => x.PublishedAt)
            .ThenBy(x => x.Id)
            .ToList();

        await AssertSameAsync(
            async session => await session.NewestOfEachShop(Since),
            published.Where(x => published.Where(y => y.Shop == x.Shop).Take(2).Contains(x))
        );

        var all = Items.OrderBy(x => x.PublishedAt).ThenBy(x => x.Id).ToList();

        await AssertSameAsync(
            async session => await session.NewestOfEachShopSince(Since),
            WithMissing(
                all.Where(x => all.Where(y => y.Shop == x.Shop).Take(12).Contains(x))
                    .Where(x => x.Rank >= 0 || x.PublishedAt >= Since)
            )
        );
    }

    [Test]
    public async Task A_page_and_the_collections_of_its_rows_are_each_in_their_order() =>
        await AssertSameAsync(
            async session =>
                [
                    .. (await session.FirstShops(Since)).Select(x =>
                        $"{x.Id}: {string.Join(' ', x.Newest)}; {string.Join(' ', x.Oldest)}"
                    ),
                ],
            [
                .. Shops
                    .Where(x => x.OpenedAt is not null)
                    .OrderByDescending(x => x.OpenedAt)
                    .ThenBy(x => x.Id)
                    .Take(2)
                    .Select(shop => (shop.Id, Items: Items.Where(x => x.Shop == shop.Id).ToList()))
                    .Select(x =>
                        $"{x.Id}: {Ids(x.Items.Where(y => y.PublishedAt >= Since).OrderByDescending(y => y.PublishedAt).ThenBy(y => y.Id).Take(3))}; {Ids(x.Items.OrderBy(y => y.PublishedAt).ThenBy(y => y.Id).Take(3))}"
                    ),
            ]
        );

    [Test]
    public async Task The_groups_are_in_the_order_of_their_key()
    {
        await AssertSameAsync(
            async session =>
                [.. (await session.Dates(Since)).Select(x => $"{x.PublishedAt:O} {x.N}")],
            Dates(Items.Where(x => x.PublishedAt >= Since))
        );

        await AssertSameAsync(
            async session =>
                [.. (await session.DatesOfAll()).Select(x => $"{x.PublishedAt:O} {x.N}")],
            Dates(Items)
        );
    }

    [Test]
    public async Task An_update_chooses_the_same_rows()
    {
        await AssertSameAsync(
            async session =>
                [.. (await session.HideFirstFailed(Since)).Order().Select(x => $"{x}")],
            [
                .. Items
                    .Where(x => x.FailedAt < Since)
                    .OrderBy(x => x.FailedAt)
                    .ThenBy(x => x.Id)
                    .Take(2)
                    .OrderBy(x => x.Id)
                    .Select(x => $"{x.Id}"),
            ]
        );

        await AssertSameAsync(
            async session => [.. (await session.HideFirst(Since)).Order().Select(x => $"{x}")],
            [
                .. Items
                    .Where(x => x.FailedAt is null)
                    .OrderBy(x => x.Id)
                    .Take(2)
                    .Select(x => $"{x.Id}"),
            ]
        );
    }

    private static DateTime? OpenedAt(int? shop) =>
        Shops.SingleOrDefault(x => x.Id == shop)?.OpenedAt;

    // A case without a missing value would prove nothing of where it goes.
    private static List<StoredItem> WithMissing(IEnumerable<StoredItem> expected)
    {
        var rows = expected.ToList();

        return rows.Any(x => x.PublishedAt is null) && rows.Any(x => x.PublishedAt is not null)
            ? rows
            : throw new InvalidOperationException("The rows have no missing value to order.");
    }

    private static string[] Dates(IEnumerable<StoredItem> items) =>
        [
            .. items
                .GroupBy(x => x.PublishedAt)
                .OrderByDescending(x => x.Key)
                .Select(x => $"{x.Key:O} {x.Count()}"),
        ];

    private static string Ids(IEnumerable<StoredItem> items) =>
        string.Join(' ', items.Select(x => x.Id));

    private static async Task AssertSameAsync(
        Func<ISession, Task<IReadOnlyList<Item>>> read,
        IEnumerable<StoredItem> expected
    ) =>
        await AssertSameAsync(
            async session => [.. (await read(session)).Select(x => $"{x.Id}")],
            [.. expected.Select(x => $"{x.Id}")]
        );

    private static async Task AssertSameAsync(
        Func<ISession, Task<IReadOnlyList<string>>> read,
        IReadOnlyList<string> expected
    )
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            foreach (var shop in Shops)
            {
                await session.AddShop(shop.Id, shop.OpenedAt);
            }

            foreach (var item in Items)
            {
                await session.AddItem(
                    item.Id,
                    item.Shop,
                    item.PublishedAt,
                    item.FailedAt,
                    item.Rank,
                    item.IsHidden
                );
            }

            return await read(session);
        });

        await Assert.That(expected).IsNotEmpty();
        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    private sealed record StoredShop(int Id, DateTime? OpenedAt);

    private sealed record StoredItem(
        int Id,
        int? Shop,
        DateTime? PublishedAt,
        DateTime? FailedAt,
        int? Rank,
        bool IsHidden
    );
}
