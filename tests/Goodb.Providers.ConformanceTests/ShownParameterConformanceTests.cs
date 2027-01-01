using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Shown;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A parameter that a condition has shown to be there (#423), with a value and without: PostgreSQL has to know the type of one
/// that only <c>is not null</c> reads, and SQLite compares by affinity.
/// </summary>
public sealed class ShownParameterConformanceTests
{
    private static readonly Guid Ana = new("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly DateTime Instant = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
    private static readonly DateTime Wall = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Unspecified);
    private static readonly DateOnly Day = new(2026, 3, 4);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_that_is_only_asked_for_has_a_type(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await Filled(harness);

        var without = await session
            .Asked(null, null, null, null, null, null, null, null)
            .FirstAsync();

        var with = await session
            .Asked("a", Ana, 1, 1.5m, Instant, Wall, Day, new EntryKey(1), [1])
            .FirstAsync();

        var absent = new[]
        {
            without.Text,
            without.Token,
            without.Number,
            without.Price,
            without.At,
            without.Wall,
            without.Day,
            without.Entry,
            without.Ids,
        };

        var present = new[]
        {
            with.Text,
            with.Token,
            with.Number,
            with.Price,
            with.At,
            with.Wall,
            with.Day,
            with.Entry,
            with.Ids,
        };

        await Assert.That(absent).DoesNotContain(true);

        await Assert.That(present).DoesNotContain(false);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_selected_choice_compares_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await Filled(harness);

        await Assert.That(await Ranks(session, null, null)).IsEqualTo("1:2 2:2 3:2");

        await Assert.That(await Ranks(session, Ana, null)).IsEqualTo("1:0 2:2 3:2");

        await Assert.That(await Ranks(session, null, "b")).IsEqualTo("1:2 2:1 3:2");

        await Assert.That(await Ranks(session, Ana, "b")).IsEqualTo("1:0 2:1 3:2");

        // The value is there whatever is given, so that C# has an 'int' and no 'int?'.
        var stored = await session.SizesOr(null).Select(x => x.Size).ToArrayAsync();

        var given = await session.SizesOr(9).Select(x => x.Size).ToArrayAsync();

        await Assert.That(stored).IsEquivalentTo([10, 20, 30], CollectionOrdering.Matching);

        await Assert.That(given).IsEquivalentTo([9, 9, 9]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_filter_that_asks_first_keeps_every_row_without_a_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await Filled(harness);

        async Task Meets(
            int[] expected,
            string? hash = null,
            Guid? owner = null,
            int? size = null,
            decimal? price = null,
            DateTime? at = null,
            DateTime? wall = null,
            DateOnly? day = null
        ) =>
            await Assert
                .That(
                    await session
                        .Matching(hash, owner, size, price, at, wall, day)
                        .Select(x => x.Id)
                        .ToArrayAsync()
                )
                .IsEquivalentTo(expected);

        await Meets([1, 2, 3]);

        await Meets([2], hash: "b");

        await Meets([1], owner: Ana);

        await Meets([1, 2], size: 20);

        await Meets([2], price: 2.50m);

        await Meets([1], at: Instant);

        await Meets([1], wall: Wall);

        await Meets([2, 3], day: Day.AddDays(1));

        await Meets(
            [1],
            hash: "a",
            owner: Ana,
            size: 10,
            price: 1.5m,
            at: Instant,
            wall: Wall,
            day: Day
        );

        await Meets([], hash: "b", owner: Ana);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_filter_that_needs_it_keeps_no_row_without_a_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await Filled(harness);

        await Assert.That(await session.WithHash(null).Select(x => x.Id).ToArrayAsync()).IsEmpty();

        await Assert
            .That(await session.WithHash("b").Select(x => x.Id).ToArrayAsync())
            .IsEquivalentTo([2]);

        await Assert.That(await session.WithPrice(null).Select(x => x.Id).ToArrayAsync()).IsEmpty();

        await Assert
            .That(await session.WithPrice(1.50m).Select(x => x.Id).ToArrayAsync())
            .IsEquivalentTo([1]);

        await Assert.That(await session.Holding(null).Select(x => x.Id).ToArrayAsync()).IsEmpty();

        await Assert
            .That(await session.Holding("c").Select(x => x.Id).ToArrayAsync())
            .IsEquivalentTo([3]);

        await Assert.That(await session.Marked(null).Select(x => x.Id).ToArrayAsync()).IsEmpty();

        await Assert
            .That(await session.Marked(7).Select(x => x.Id).ToArrayAsync())
            .IsEquivalentTo([1]);

        await Assert
            .That(await session.ByFunction(null).Select(x => x.Id).ToArrayAsync())
            .IsEmpty();

        await Assert
            .That(await session.ByFunction(30).Select(x => x.Id).ToArrayAsync())
            .IsEquivalentTo([3]);

        await Assert.That(await session.MarksOf(null).Select(x => x.Id).ToArrayAsync()).IsEmpty();

        await Assert
            .That(await session.MarksOf(new EntryKey(2)).Select(x => x.Id).ToArrayAsync())
            .IsEquivalentTo([2]);
    }

    // '!' of a condition that is false without a value is true, and not missing.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_is_not_so_holds_without_a_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await Filled(harness);

        await Assert
            .That(await session.WithoutHash(null).Select(x => x.Id).ToArrayAsync())
            .IsEquivalentTo([1, 2, 3]);

        await Assert
            .That(await session.WithoutHash("b").Select(x => x.Id).ToArrayAsync())
            .IsEquivalentTo([1, 3]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_order_compares_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await Filled(harness);

        var without = await session.FirstWith(null).Select(x => x.Id).ToArrayAsync();

        var with = await session.FirstWith("c").Select(x => x.Id).ToArrayAsync();

        await Assert.That(string.Join(',', without)).IsEqualTo("1,2,3");

        await Assert.That(string.Join(',', with)).IsEqualTo("3,1,2");

        // What is always there is ordered without a place for NULL.
        var ascending = await session.Ranked(null).Select(x => x.Id).ToArrayAsync();
        var turned = await session.Ranked(-1).Select(x => x.Id).ToArrayAsync();
        await Assert.That(string.Join(',', ascending)).IsEqualTo("1,2,3");
        await Assert.That(string.Join(',', turned)).IsEqualTo("3,2,1");
    }

    // What is always there is counted without the NULL that a distinct 'count' counts as one.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Distinct_values_are_counted(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await Filled(harness);

        var without = await session.Kinds(null).Select(x => x.Kinds).ToArrayAsync();
        var with = await session.Kinds(5).Select(x => x.Kinds).ToArrayAsync();

        await Assert.That(without).IsEquivalentTo([1, 1]);
        await Assert.That(with).IsEquivalentTo([1, 1]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_key_of_a_map_is_sought_with_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await Filled(harness);

        var without = await session.Labelled(null).ToArrayAsync();

        var zero = await session.Labelled(0).ToArrayAsync();

        await Assert
            .That(without.Select(x => $"{x.Id}{x.Label}"))
            .IsEquivalentTo(["1all", "2all", "3all"]);

        await Assert.That(zero.Select(x => $"{x.Id}{x.Label}")).IsEquivalentTo(["2zero"]);
    }

    // A missing key is sent as some value of its type, which here is a key of the first row.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_key_finds_no_key_that_is_stored(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await WithKeys(harness);

        await Assert
            .That(await Keyed(session, null, null))
            .IsEqualTo("1:False none False none|2:False none False none|3:False none False none");

        await Assert.That(await Ids(session.WithCode(null).Select(x => x.Id))).IsEqualTo("");

        await Assert.That(await Ids(session.WithTime(null).Select(x => x.Id))).IsEqualTo("");

        await Assert
            .That(await Ids(session.WithCodeOrAll(null).Select(x => x.Id)))
            .IsEqualTo("1 2 3");

        await Assert
            .That(await Ids(session.WithTimeOrAll(null).Select(x => x.Id)))
            .IsEqualTo("1 2 3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_that_is_given_finds_its_own(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await WithKeys(harness);

        // What is sent for a missing key is found as any other where it is given.
        await Assert
            .That(await Keyed(session, Guid.Empty, DateTime.UnixEpoch))
            .IsEqualTo("1:True empty True epoch|2:False  False |3:False  False ");

        await Assert
            .That(await Keyed(session, Ana, Instant))
            .IsEqualTo("1:False  False |2:True ana True instant|3:False  False ");

        await Assert.That(await Ids(session.WithCode(Guid.Empty).Select(x => x.Id))).IsEqualTo("1");

        await Assert.That(await Ids(session.WithCode(Ana).Select(x => x.Id))).IsEqualTo("2");

        await Assert.That(await Ids(session.WithCodeOrAll(Ana).Select(x => x.Id))).IsEqualTo("2");

        await Assert
            .That(await Ids(session.WithTime(DateTime.UnixEpoch).Select(x => x.Id)))
            .IsEqualTo("1");

        await Assert.That(await Ids(session.WithTime(Instant).Select(x => x.Id))).IsEqualTo("2");

        await Assert
            .That(await Ids(session.WithTimeOrAll(Instant).Select(x => x.Id)))
            .IsEqualTo("2");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_is_looked_in(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await Filled(harness);

        async Task Meets(int[] among, int[] notAmong, IReadOnlyList<int>? ids)
        {
            await Assert
                .That(await session.Among(ids).Select(x => x.Id).ToArrayAsync())
                .IsEquivalentTo(among);

            await Assert
                .That(await session.NotAmong(ids).Select(x => x.Id).ToArrayAsync())
                .IsEquivalentTo(notAmong);
        }

        await Meets([], [1, 2, 3], ids: null);

        await Meets([], [1, 2, 3], ids: []);

        await Meets([1, 3], [2], ids: [1, 3]);

        await Assert
            .That(await session.AtAny().Select(x => x.Id).ToArrayAsync())
            .IsEquivalentTo([1, 2, 3]);

        await Assert
            .That(await session.AtAny(moments: [Instant]).Select(x => x.Id).ToArrayAsync())
            .IsEquivalentTo([1]);

        await Assert
            .That(await session.AtAny(walls: [Wall]).Select(x => x.Id).ToArrayAsync())
            .IsEquivalentTo([1]);

        await Assert
            .That(await session.AtAny(hashes: ["b", "c"]).Select(x => x.Id).ToArrayAsync())
            .IsEquivalentTo([2, 3]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_delete_compares_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await harness.Factory.OpenSessionAsync();

        await AddEntries(session);

        await Assert.That(await session.ForgetOf(null)).IsEqualTo(0);

        await Assert.That(await session.Forget("none", null)).IsEqualTo(0);

        await Assert.That(await session.Forget("c", null)).IsEqualTo(1);

        await Assert.That(await session.Forget("none", Ana)).IsEqualTo(1);

        await Assert.That(await session.ForgetOf(Ana)).IsEqualTo(0);

        await Assert.That(await Sizes(session)).IsEquivalentTo([20]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_update_compares_it_and_assigns_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await Filled(harness);

        await Assert.That(await session.Resize(99, null)).IsEqualTo(0);

        await Assert.That(await session.Resize(99, "b")).IsEqualTo(1);

        await Assert.That(await session.ResizeOrKeep(1, null)).IsEqualTo(1);

        await Assert.That(await session.ResizeOrKeep(3, 5)).IsEqualTo(1);

        await Assert.That(await Sizes(session)).IsEquivalentTo([10, 99, 5]);

        // Through a reference the condition goes inside of an 'EXISTS', and what shows the value stays outside.
        await Assert.That(await session.Remark(70, null)).IsEqualTo(0);

        await Assert.That(await session.Remark(70, "a")).IsEqualTo(1);

        await Assert.That(await MarkSizes(session)).IsEquivalentTo([70, 8]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_else_update_if_compares_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await Filled(harness);

        await Assert.That(await session.PutMark(1, 1, 50, null)).IsEqualTo(0);

        await Assert.That(await session.PutMark(1, 1, 50, 6)).IsEqualTo(0);

        await Assert.That(await session.PutMark(1, 1, 50, 7)).IsEqualTo(1);

        await Assert.That(await session.PutMark(3, 1, 9, null)).IsEqualTo(1);

        await Assert.That(await MarkSizes(session)).IsEquivalentTo([50, 8, 9]);
    }

    private static async Task<ISession> Filled(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();

        await AddEntries(session);

        await session.AddMark(1, 1, 7);

        await session.AddMark(2, 2, 8);

        return session;
    }

    private static async Task<ISession> WithKeys(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();

        await session.AddKeyed(
            1,
            new Dictionary<Guid, string> { [Guid.Empty] = "empty" },
            new Dictionary<DateTime, string> { [DateTime.UnixEpoch] = "epoch" }
        );

        await session.AddKeyed(
            2,
            new Dictionary<Guid, string> { [Ana] = "ana" },
            new Dictionary<DateTime, string> { [Instant] = "instant" }
        );

        await session.AddKeyed(
            3,
            new Dictionary<Guid, string>(),
            new Dictionary<DateTime, string>()
        );

        return session;
    }

    private static async Task AddEntries(ISession session)
    {
        await session.AddEntry(
            1,
            "a",
            Ana,
            10,
            1.5m,
            Instant,
            Wall,
            Day,
            new Dictionary<int, string> { [1] = "one" }
        );

        await session.AddEntry(
            2,
            "b",
            null,
            20,
            2.5m,
            Instant.AddDays(1),
            Wall.AddDays(1),
            Day.AddDays(1),
            new Dictionary<int, string> { [0] = "zero" }
        );

        await session.AddEntry(
            3,
            "c",
            Guid.Empty,
            30,
            3.5m,
            Instant.AddDays(2),
            Wall.AddDays(2),
            Day.AddDays(2),
            new Dictionary<int, string>()
        );
    }

    // Each row with its rank, as 'id:rank'.
    private static async Task<string> Ranks(ISession session, Guid? owner, string? hash) =>
        string.Join(
            " ",
            await session.ByPriority(owner, hash).Select(x => $"{x.Id}:{x.Rank}").ToArrayAsync()
        );

    private static async Task<string> Keyed(ISession session, Guid? code, DateTime? time) =>
        string.Join(
            "|",
            await session
                .Keyed(code, time)
                .Select(x => $"{x.Id}:{x.HasCode} {x.OfCode} {x.HasTime} {x.OfTime}")
                .ToArrayAsync()
        );

    private static async Task<string> Ids(IAsyncEnumerable<int> ids) =>
        string.Join(" ", await ids.ToArrayAsync());

    private static async Task<int[]> Sizes(ISession session) =>
        await session.SizesOr(null).Select(x => x.Size).ToArrayAsync();

    private static async Task<int[]> MarkSizes(ISession session) =>
        await session.Marks().Select(x => x.Size).ToArrayAsync();
}
