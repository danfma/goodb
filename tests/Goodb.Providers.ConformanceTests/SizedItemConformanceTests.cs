using Goodb.Providers.ConformanceTests.Schema.SizedItems;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>079: sizes in the members of a record and in the key of an owner (048), and under indexes (063).</summary>
public sealed class SizedItemConformanceTests
{
    private static readonly Line Small = new("a-1", null, 1.50m, null);
    private static readonly Line Full = new("abcdef", "label", 999.99m, 1.1234m);

    private static readonly Line Rounded = Small with { Price = 1.239m };

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Items_within_their_sizes_are_written_read_searched_and_removed(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddBasket(1, "first", "open", 10.25m, [Small]);
        await session.AppendLine(1, Full);
        await session.NameLine(1, "full", Full);

        var basket = (await session.BasketOf(1)).Single();

        await Assert.That(basket.Lines).IsEquivalentTo([Small, Full]);
        await Assert.That(basket.Named["full"]).IsEqualTo(Full);

        await Assert
            .That(await session.BasketsWithPrice(999.99m))
            .Count()
            .IsEqualTo(1);
        await Assert.That(await session.BasketsWithPrice(999.991m)).IsEmpty();

        await session.RemoveLine(1, Full);

        await Assert.That((await session.BasketOf(1)).Single().Lines).IsEquivalentTo([Small]);
    }

    // PostgreSQL would round the member of an item as it rounds that of an entity.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_that_its_column_would_round_is_refused_before_anything_is_written(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await RefusedAsync(async () =>
            await session.AddBasket(1, "a", "open", 1m, [Small, Rounded])
        );
        await Assert.That(await session.BasketOf(1)).IsEmpty();

        await session.AddBasket(1, "a", "open", 1m, []);

        await RefusedAsync(async () => await session.AppendLine(1, Rounded));
        await RefusedAsync(async () => await session.NameLine(1, "x", Rounded));

        await RefusedAsync(async () =>
            await session.NameLines(1, new Dictionary<string, Line> { ["x"] = Rounded })
        );

        // A value to compare is no value to keep.
        await session.RemoveLine(1, Rounded);

        var basket = (await session.BasketOf(1)).Single();
        await Assert.That(basket.Lines).IsEmpty();
        await Assert.That(basket.Named).IsEmpty();
    }

    // A member of a record is assigned as a parameter is (055).
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_record_that_a_column_would_round_is_refused_before_it_is_sent(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddBand(1, 1.5m);

        await RoundedAsync(() => session.AddLoose(new(1, 1.239m, null)).AsTask(), "Loose.price");
        await RoundedAsync(() => session.AddLoose(new(1, 1m, 1.25m)).AsTask(), "Loose.coarse");
        await RoundedAsync(
            () => session.AddLooseTwice(new(1, 1.25m, null)).AsTask(),
            "Loose.coarse"
        );
        await RoundedAsync(() => session.AddLooseOrNone(1, 1.239m).AsTask(), "Loose.price");
        await RoundedAsync(() => session.AddLooseInParentheses(1, 1.239m).AsTask(), "Loose.price");

        await Assert.That(await session.Loose()).IsEmpty();

        await session.AddLoose(new(1, 1.250m, 1.5m));
        await session.AddLooseOrNone(2, null);

        await Assert
            .That((await session.Loose()).Select(x => (x.Id, x.Price, x.Coarse)))
            .IsEquivalentTo([(1, 1.25m, 1.5m), (2, 0m, (decimal?)null)]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_with_a_value_that_a_column_would_round_writes_no_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await RoundedAsync(
            () => session.AddAllLoose([new(1, 1m, null), new(2, 1.239m, null)]).AsTask(),
            "Loose.price"
        );
        await RoundedAsync(
            () => session.AddAllLoose([new(1, 1m, null), new(2, 1m, 1.25m)]).AsTask(),
            "Loose.coarse"
        );

        // The update of the conflict gives the value to a column of fewer digits.
        await RoundedAsync(
            () => session.PutAllLoose([new(1, 1.25m, null)]).AsTask(),
            "Loose.coarse"
        );

        await Assert.That(await session.Loose()).IsEmpty();

        await session.AddAllLoose([new(1, 1.25m, 1.5m), new(2, 1m, null)]);

        await Assert
            .That((await session.Loose()).Select(x => (x.Id, x.Price, x.Coarse)))
            .IsEquivalentTo([(1, 1.25m, 1.5m), (2, 1m, (decimal?)null)]);
    }

    // PostgreSQL would round the key to that of another row; SQLite has the foreign key.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_that_a_record_holds_is_not_rounded_to_another(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddBand(1, 1.5m);

        await Assert
            .That(async () => await session.AddBanded(new(1, new(1, 1.46m))))
            .Throws<Exception>();
        await Assert
            .That(async () => await session.AddAllBanded([new(1, new(1, 1.46m))]))
            .Throws<Exception>();

        await Assert.That(await session.Loose()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_that_does_not_fit_is_refused_by_the_database(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddBasket(1, "a", "open", 1m, [Small]);

        await Assert
            .That(async () => await session.AppendLine(1, Small with { Sku = "abcdefg" }))
            .Throws<Exception>();

        await Assert
            .That(async () => await session.AppendLine(1, Small with { Label = "labels" }))
            .Throws<Exception>();

        await Assert
            .That(async () => await session.AppendLine(1, Small with { Price = 1000m }))
            .Throws<Exception>();

        await Assert.That((await session.BasketOf(1)).Single().Lines).IsEquivalentTo([Small]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_items_of_an_owner_with_a_sized_key_are_its_own(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddShelf("abcd", new HashSet<string> { "x", "y" });
        await session.AddShelf("abc", new HashSet<string> { "z" });

        await Assert
            .That((await session.ShelfOf("abcd")).Single().Marks)
            .IsEquivalentTo(["x", "y"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_conflict_meets_the_partial_index_over_a_sized_member(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddBasket(1, "a", "closed", 1m, []);
        await session.OpenBasket(2, "a", 2m);
        await session.OpenBasket(3, "a", 3.5m);

        await Assert.That(await session.BasketOf(3)).IsEmpty();
        await Assert.That((await session.BasketOf(2)).Single().Total).IsEqualTo(3.5m);
        await Assert.That(await session.DearBaskets("a")).Count().IsEqualTo(1);
    }

    // 083: 'else update same', 'update ... matched by ... else insert same', and 'if' conditions over sized decimals.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Matched_by_same_and_update_else_insert_hold_decimal_places_without_rounding_if(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddBand(1, 1.5m);

        await RoundedAsync(
            async () => await session.UpsertLooseSame(1, 1.234m, 1.5m),
            "Loose.price"
        );

        await RoundedAsync(
            async () => await session.UpsertLooseSame(1, 1.25m, 1.23m),
            "Loose.coarse"
        );

        await session.UpsertLooseSame(1, 1.25m, 1.5m);
        await session.UpsertLooseSame(1, 2.50m, 2.5m);

        await RoundedAsync(
            async () => await session.UpdateOrInsertLoose(1, 3.123m, null),
            "Loose.price"
        );

        await Assert
            .That(async () => await session.UpdateOrInsertLoose(2, 3.25m, new(1, 1.46m)))
            .Throws<Exception>();

        await session.UpdateOrInsertLoose(2, 3.25m, new(1, 1.5m));
        await session.UpdateOrInsertLoose(2, 4.75m, new(1, 1.5m));

        await Assert
            .That((await session.Loose()).Select(x => (x.Id, x.Price, x.Coarse)))
            .IsEquivalentTo([(1, 2.50m, (decimal?)2.5m), (2, 4.75m, (decimal?)null)]);

        // 'if b.total == floor' compares without rounding 'floor': 1.239 does not match 1.24.
        await session.OpenBasket(10, "a", 1.24m);
        await session.OpenBasketWhenTotal(11, "a", 9.99m, 1.239m);

        await Assert.That((await session.BasketOf(10)).Single().Total).IsEqualTo(1.24m);
    }

    [Test]
    [NotInParallel("explaining-postgres")]
    public async Task Filters_over_sized_members_use_their_indexes()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await harness.PlanWithIndexesAsync();
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.BasketsAt(3.5m);
        await session.DearBaskets("a");
        await session.ShelfOf("abc");

        var log = await harness.ServerLogWithAsync("sized_shelves_pkey");

        await Assert.That(log).Contains("Index Scan using sized_baskets_dear");
        await Assert.That(log).Contains("Index Cond: (total = 3.5)");
    }

    private static async Task RoundedAsync(Func<Task> write, string member) =>
        await Assert.That(write).Throws<ArgumentException>().WithMessageContaining(member + " is ");

    private static async Task RefusedAsync(Func<Task> write) =>
        await Assert
            .That(write)
            .Throws<ArgumentException>()
            .WithMessageContaining("price is Decimal(5, 2), which holds 2 digits after the point");
}
