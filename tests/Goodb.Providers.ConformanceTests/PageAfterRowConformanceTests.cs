using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.PagePositions;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 122: the pages after the last row of the one before are the whole list, with each row once, over rows that tie in the first
/// key. The order is that of the database, which the same query without a position gives.
/// </summary>
public sealed class PageAfterRowConformanceTests
{
    private const int Posts = 60;

    private const int Everything = 1000;

    private static readonly DateTime First = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly string[] Names = ["a", "B", "b", "A", "é", "z", "_x", "a b", "ab", ""];

    private static readonly decimal[] Prices = [10m, 9.5m, -3m, 100.25m, 0m, 9.50001m, 2m];

    // Each asks for the page after a row, or for the first one.
    private static readonly Dictionary<
        string,
        Func<ISession, Post?, int, ValueTask<IReadOnlyList<Post>>>
    > Walks = new()
    {
        ["newest"] = (s, x, n) => s.Newest(x?.At, x?.Id, n),
        ["oldest"] = (s, x, n) => s.Oldest(x?.At, x?.Id, n),
        ["newest, first added"] = (s, x, n) => s.NewestFirstAdded(x?.At, x?.Id, n),
        ["oldest, last added"] = (s, x, n) => s.OldestLastAdded(x?.At, x?.Id, n),
        ["three keys"] = (s, x, n) => s.ByThree(x?.At, x?.Size, x?.Id, n),
        ["uuid"] = (s, x, n) => s.ByCode(x?.Code, n),
        ["date"] = (s, x, n) => s.ByDay(x?.Day, x?.Code, n),
        ["local time"] = (s, x, n) => s.ByWall(x?.Wall, x?.Id, n),
        ["double"] = (s, x, n) => s.ByRate(x?.Rate, x?.Id, n),
        ["decimal"] = (s, x, n) => s.ByPrice(x?.Price, x?.Id, n),
        ["decimal, mixed"] = (s, x, n) => s.ByPriceMixed(x?.Price, x?.Id, n),
        ["string"] = (s, x, n) => s.ByName(x?.Name, x?.Id, n),
        ["scalar"] = (s, x, n) => s.ByLabel(x?.Label, x?.Id, n),
        ["computed"] = (s, x, n) => s.ByLength(x?.Name.Length, x?.Id, n),
        ["bool"] = (s, x, n) => s.ByDone(x?.Done, x?.Id, n),
        ["optional"] = (s, x, n) => s.Seen(x?.SeenAt, x?.Id, n),
        ["first of writers"] = (s, x, n) => s.FirstOfWriters(x?.At, x?.Id, n),
        ["among oldest"] = (s, x, n) => s.AmongOldest(x?.At, x?.Id, n),
        ["optional, among oldest"] = (s, x, n) => s.SeenAmongOldest(x?.SeenAt, x?.Id, n),
        ["optional, first of writers"] = (s, x, n) => s.SeenFirstOfWriters(x?.SeenAt, x?.Id, n),
    };

    private static readonly Dictionary<string, int> Counts = new()
    {
        ["optional"] = Enumerable.Range(1, Posts).Count(x => x % 3 != 0),
        ["first of writers"] = 6,
        ["among oldest"] = 30,
        ["optional, among oldest"] = 30,
        ["optional, first of writers"] = 4,
    };

    public static IEnumerable<string> Orders() => Walks.Keys;

    [Test]
    [MethodDataSource(nameof(Orders))]
    public async Task The_pages_are_the_whole_list(string order)
    {
        var walk = Walks[order];

        await OnBothAsync(async session =>
        {
            var whole = Ids(await walk(session, null, Everything));

            await Assert.That(whole.Distinct().Count()).IsEqualTo(whole.Count);
            await Assert.That(whole.Count).IsEqualTo(Counts.GetValueOrDefault(order, Posts));

            // Pages that end inside rows that tie, and between them.
            foreach (var size in (int[])[1, 4, 7])
            {
                var joined = Ids(await WalkAsync(session, walk, size));

                await Assert.That(joined).IsEquivalentTo(whole, CollectionOrdering.Matching);
            }
        });
    }

    [Test]
    public async Task The_order_itself_is_that_of_each_key()
    {
        var expected = Enumerable.Range(1, Posts).OrderByDescending(AtOf).ThenBy(x => x).ToList();

        await OnBothAsync(async session =>
        {
            var after = expected[16];
            var page = Ids(await session.NewestFirstAdded(AtOf(after), after, 9));

            await Assert
                .That(page)
                .IsEquivalentTo(expected.Skip(17).Take(9), CollectionOrdering.Matching);
        });
    }

    // One row of the table may be gone since: the position is a place, and not a row.
    [Test]
    public async Task A_position_that_no_row_has_begins_at_the_next_one() =>
        await OnBothAsync(async session =>
        {
            var whole = await session.Oldest(null, null, Everything);
            var page = await session.Oldest(AtOf(1).AddMinutes(1), 0, 3);

            await Assert
                .That(Ids(page))
                .IsEquivalentTo(
                    Ids(whole.Where(x => x.At > AtOf(1)).Take(3)),
                    CollectionOrdering.Matching
                );
        });

    [Test]
    public async Task A_value_of_a_let_is_a_position() =>
        await OnBothAsync(async session =>
        {
            var whole = Ids(await session.Newest(null, null, Everything));
            var page = Ids(await session.AfterKey(whole[10], 5));

            await Assert
                .That(page)
                .IsEquivalentTo(whole.Skip(11).Take(5), CollectionOrdering.Matching);
        });

    [Test]
    public async Task The_key_of_another_row_is_a_key() =>
        await OnBothAsync(async session =>
        {
            var names = new Dictionary<int, string>
            {
                [1] = "Ana",
                [2] = "Bruno",
                [3] = "Ana",
            };

            var whole = await session.ByWriter(null, null, Everything);

            var walked = await WalkAsync(
                session,
                (s, x, n) => s.ByWriter(x is null ? null : names[x.Author.Id], x?.Id, n),
                7
            );

            await Assert.That(whole.Count).IsEqualTo(Posts);
            await Assert.That(Ids(walked)).IsEquivalentTo(Ids(whole), CollectionOrdering.Matching);
        });

    [Test]
    public async Task A_computed_key_that_may_be_missing_is_one_where_the_same_is_there() =>
        await OnBothAsync(async session =>
        {
            var lengths = new Dictionary<int, int> { [1] = 2, [3] = 5 };
            var whole = await session.ByLengthOfNick(null, null, Everything);

            var walked = await WalkAsync(
                session,
                (s, x, n) => s.ByLengthOfNick(x is null ? null : lengths[x.Author.Id], x?.Id, n),
                7
            );

            await Assert.That(whole.Count).IsEqualTo(40);
            await Assert.That(Ids(walked)).IsEquivalentTo(Ids(whole), CollectionOrdering.Matching);
        });

    [Test]
    public async Task Distinct_rows_have_pages_too() =>
        await OnBothAsync(async session =>
        {
            var whole = (await session.Sizes(null, null, Everything)).Select(x => x.Id).ToList();
            var walked = new List<int>();
            var page = await session.Sizes(null, null, 7);

            while (page.Count > 0)
            {
                walked.AddRange(page.Select(x => x.Id));
                page = await session.Sizes(page[^1].Size, page[^1].Id, 7);
            }

            await Assert.That(whole.Count).IsEqualTo(Posts);
            await Assert.That(walked).IsEquivalentTo(whole, CollectionOrdering.Matching);
        });

    [Test]
    public async Task A_query_in_parentheses_has_its_own_position() =>
        await OnBothAsync(async session =>
        {
            var whole = await session.Oldest(null, null, Everything);
            var after = whole[20];
            var writers = await session.PostsOfWriters(after.At, after.Id);

            foreach (var writer in writers)
            {
                var expected = whole.Skip(21).Where(x => x.Author.Id == writer.Id).Take(3);

                await Assert
                    .That(writer.Posts.Select(x => x.Id))
                    .IsEquivalentTo(Ids(expected), CollectionOrdering.Matching);
            }

            await Assert.That(writers.Count).IsEqualTo(3);
        });

    [Test]
    public async Task A_query_in_parentheses_begins_after_the_value_of_its_let() =>
        await OnBothAsync(async session =>
        {
            var byTime = await session.NewestFirstAdded(null, null, Everything);
            var afterKey = await session.PostsOfWritersAfterKey(byTime[20].Id);

            var byPrice = await session.ByPrice(null, null, Everything);
            var afterPrice = await session.PostsOfWritersAfterPrice(byPrice[20].Id);

            await Assert
                .That(afterKey.SelectMany(x => x.Posts.Select(y => (x.Id, y.Id))))
                .IsEquivalentTo(
                    ThreeOfEach([1, 2, 3], byTime.Skip(21)),
                    CollectionOrdering.Matching
                );

            await Assert
                .That(afterPrice.SelectMany(x => x.Posts.Select(y => (x.Id, y.Id))))
                .IsEquivalentTo(ThreeOfEach([1, 2], byPrice.Skip(21)), CollectionOrdering.Matching);
        });

    [Test]
    public async Task The_rows_of_a_page_keep_their_collections() =>
        await OnBothAsync(async session =>
        {
            var first = await session.WritersPage(null, null, 1);
            var rest = await session.WritersPage(first[0].Name, first[0].Id, 5);

            await Assert
                .That(first.Concat(rest).Select(x => $"{x.Id} {x.Posts.Count}"))
                .IsEquivalentTo(["1 20", "3 20", "2 20"], CollectionOrdering.Matching);
        });

    [Test]
    public async Task Rows_after_a_position_are_counted_through_a_join() =>
        await OnBothAsync(async session =>
            await Assert.That((await session.PostsAfterWriter(1)).Posts).IsEqualTo(40)
        );

    [Test]
    public async Task Without_a_take_it_is_every_row_after_it() =>
        await OnBothAsync(async session =>
        {
            var whole = await session.NewestFirstAdded(null, null, Everything);
            var rest = await session.Rest(whole[30].At, whole[30].Id).ToListAsync();

            await Assert
                .That(Ids(rest))
                .IsEquivalentTo(Ids(whole.Skip(31)), CollectionOrdering.Matching);
        });

    [Test]
    [Arguments(1)]
    [Arguments(4)]
    [Arguments(7)]
    public async Task A_key_of_a_row_joined_by_a_path_pages_the_list(int size) =>
        await OnBothAsync(async session =>
        {
            var byAuthor = await session.ByAuthorName(null, null, Everything);

            var byAuthorWalked = await PagesAsync(
                await session.ByAuthorName(null, null, size),
                x => session.ByAuthorName(x.Name, x.Id, size)
            );

            var byWriter = await session.PostsByWriter(null, null, null, Everything);

            var byWriterWalked = await PagesAsync(
                await session.PostsByWriter(null, null, null, size),
                x => session.PostsByWriter(x.Name, x.Writer, x.Id, size)
            );

            await Assert.That(byAuthor.Select(x => x.Id).Distinct().Count()).IsEqualTo(Posts);
            await Assert.That(byWriter.Select(x => x.Id).Distinct().Count()).IsEqualTo(Posts);

            await Assert.That(byAuthorWalked).IsEquivalentTo(byAuthor, CollectionOrdering.Matching);

            await Assert.That(byWriterWalked).IsEquivalentTo(byWriter, CollectionOrdering.Matching);
        });

    // SQLite has no lock of a row.
    [Test]
    public async Task Locked_rows_have_pages_too()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await FillAsync(session);

        await using var transaction = await session.BeginTransactionAsync();
        var whole = Ids(await session.Oldest(null, null, Everything));
        var walked = Ids(await WalkAsync(session, (s, x, n) => s.Locked(x?.At, x?.Id, n), 7));
        await transaction.CommitAsync();

        await Assert.That(walked).IsEquivalentTo(whole, CollectionOrdering.Matching);
    }

    [Test]
    public async Task Rows_locked_after_a_key_of_a_joined_row_have_pages_too()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await FillAsync(session);

        await using var transaction = await session.BeginTransactionAsync();
        var whole = await session.LockedByAuthor(null, null, Everything);

        var walked = await PagesAsync(
            await session.LockedByAuthor(null, null, 7),
            x => session.LockedByAuthor(x.Name, x.Id, 7)
        );

        await transaction.CommitAsync();

        await Assert.That(whole.Count).IsEqualTo(Posts);

        await Assert
            .That(walked.Select(x => x.Id))
            .IsEquivalentTo(whole.Select(x => x.Id), CollectionOrdering.Matching);
    }

    // The pages that follow the first, each after the last row of the one before.
    private static async Task<List<T>> PagesAsync<T>(
        IReadOnlyList<T> first,
        Func<T, ValueTask<IReadOnlyList<T>>> next
    )
    {
        var rows = new List<T>();
        var page = first;

        // A position that does not move would go on without an end.
        while (page.Count > 0 && rows.Count <= Posts)
        {
            rows.AddRange(page);
            page = await next(page[^1]);
        }

        return rows;
    }

    private static async Task<List<Post>> WalkAsync(
        ISession session,
        Func<ISession, Post?, int, ValueTask<IReadOnlyList<Post>>> walk,
        int size
    )
    {
        var rows = new List<Post>();
        var page = await walk(session, null, size);

        // A position that does not move would go on without an end.
        while (page.Count > 0 && rows.Count <= Posts)
        {
            rows.AddRange(page);
            page = await walk(session, page[^1], size);
        }

        return rows;
    }

    private static IEnumerable<(int Writer, int Post)> ThreeOfEach(
        IEnumerable<int> writers,
        IEnumerable<Post> posts
    )
    {
        var left = posts.ToLookup(x => x.Author.Id);

        return writers.SelectMany(writer => left[writer].Take(3).Select(x => (writer, x.Id)));
    }

    private static List<int> Ids(IEnumerable<Post> posts) => [.. posts.Select(x => x.Id)];

    private static DateTime AtOf(int id) => First.AddHours(id * 7 % 11);

    private static async Task OnBothAsync(Func<ISession, Task> check)
    {
        foreach (var provider in (string[])["postgres", "sqlite"])
        {
            await using var harness = await ProviderHarness.CreateAsync(provider);
            await using var session = await harness.Factory.OpenSessionAsync();
            await FillAsync(session);
            await check(session);
        }
    }

    private static async Task FillAsync(ISession session)
    {
        await session.AddWriter(1, "Ana", "an");
        await session.AddWriter(2, "Bruno", null);
        await session.AddWriter(3, "Ana", "anita");

        foreach (var id in Enumerable.Range(1, Posts))
        {
            await session.AddPost(
                id,
                new Guid(id * 7919 % 251, (short)id, 0, [1, 2, 3, 4, 5, 6, 7, (byte)(id * 37)]),
                AtOf(id),
                new DateOnly(2026, 1, 1).AddDays(id % 5),
                new DateTime(2026, 1, 1, id % 4, 0, 0, DateTimeKind.Unspecified),
                id * 5 % 9,
                (id * 3 % 8 / 4.0) - 1,
                Prices[id % Prices.Length],
                Names[id % Names.Length],
                Names[id * 3 % Names.Length],
                id % 2 == 0,
                id % 3 == 0 ? null : First.AddHours(id % 7),
                (id % 3) + 1
            );
        }
    }
}
