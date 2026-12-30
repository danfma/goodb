using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Picking;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 094: <c>pick n per key</c> keeps the first rows of each key, on both databases.</summary>
public sealed class PickConformanceTests
{
    // Of product 1: 13, 12, 11 (the newest first); of 2: 22, 21; of 3: 31; of none: 42, 41.
    private static async Task<ProviderHarness> SeededAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.PickAddProduct(1, "tea");
        await session.PickAddProduct(2, "salt");
        await session.PickAddProduct(3, "rice");
        await session.PickAddRegion("br", 1);
        await session.PickAddRegion("br", 2);

        await AddAsync(session, 11, 1, 1, since: 5, 4.0m, paid: true, "open");
        await AddAsync(session, 12, 1, 2, since: 15, 3.0m, paid: false, "open");
        await AddAsync(session, 13, 1, 1, since: 25, 9.5m, paid: false, "closed");
        await AddAsync(session, 21, 2, null, since: 12, 10.0m, paid: true, "closed");
        await AddAsync(session, 22, 2, 2, since: 22, 2.0m, paid: true, "open");
        await AddAsync(session, 31, 3, null, since: 8, 4.00m, paid: false, "closed");
        await AddAsync(session, 41, null, 1, since: 3, 7.0m, paid: true, "open");
        await AddAsync(session, 42, null, null, since: 30, 8.0m, paid: false, "open");

        await session.PickAddLabel(1, new PriceKey(13), "b");
        await session.PickAddLabel(2, new PriceKey(13), "a");
        await session.PickAddLabel(3, new PriceKey(12), "c");
        await session.PickAddLabel(4, new PriceKey(22), "d");

        return harness;
    }

    private static async Task AddAsync(
        ISession session,
        int id,
        int? product,
        int? region,
        int since,
        decimal amount,
        bool paid,
        string status
    ) =>
        await session.PickAddPrice(
            id,
            product is { } p ? new ProductKey(p) : null,
            region is { } r ? new RegionKey("br", r) : null,
            since,
            amount,
            paid,
            status
        );

    private static string Said<T>(IEnumerable<T> rows, Func<T, object?> read) =>
        string.Join(" ", rows.Select(x => Convert.ToString(read(x), CultureInfo.InvariantCulture)));

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task One_and_several_rows_of_each_key_come_in_the_order(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var current = await session.PickCurrent();

        // The rows without a product are those of one key.
        await Assert.That(Said(current, x => x.Id)).IsEqualTo("42 13 22 31");
        await Assert.That(current[1].Amount).IsEqualTo(9.5m);

        await Assert.That(Said(await session.PickSome(0), x => x.Id)).IsEqualTo("");
        await Assert.That(Said(await session.PickSome(1), x => x.Id)).IsEqualTo("42 13 22 31");

        await Assert
            .That(Said(await session.PickSome(2), x => x.Id))
            .IsEqualTo("42 13 22 12 21 31 41");

        await Assert
            .That(async () => await session.PickSome(-1))
            .Throws<ArgumentOutOfRangeException>();

        var streamed = new List<int>();

        await foreach (var row in session.PickStreamed())
        {
            streamed.Add(row.Id);
        }

        await Assert.That(Said(streamed, x => x)).IsEqualTo("42 13 22 31");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Keys_are_told_apart_as_those_of_a_group(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(Said(await session.PickByTwoKeys(), x => x.Id))
            .IsEqualTo("42 13 22 12 21 31");

        // Every part of the key of a region, and one key for the rows without one.
        await Assert.That(Said(await session.PickByRegion(), x => x.Id)).IsEqualTo("42 13 22");

        // 4.0 and 4.00 are one amount.
        await Assert
            .That(Said(await session.PickByAmount(), x => x.Id))
            .IsEqualTo("11 12 13 21 22 41 42");

        await Assert
            .That(Said(await session.PickByComputed(), x => $"{x.Id}:{x.Decade}:{x.Twice}"))
            .IsEqualTo("42:3:6 13:2:4 12:1:2");

        await Assert
            .That(Said(await session.PickByNavigation(), x => $"{x.Id}:{x.Name}"))
            .IsEqualTo("42: 13:tea 22:salt 31:rice");

        await Assert
            .That(Said(await session.PickJoined(), x => $"{x.Id}:{x.Name}"))
            .IsEqualTo("13:tea 22:salt 31:rice");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_where_before_chooses_the_candidates_and_one_after_among_the_chosen(
        string provider
    )
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(Said(await session.PickAmong("open"), x => x.Id)).IsEqualTo("42 22 12");

        await Assert
            .That(Said(await session.PickWhoseLastIs("open"), x => x.Id))
            .IsEqualTo("42 22");

        await Assert
            .That(Said(await session.PickOptionalFilters(), x => x.Id))
            .IsEqualTo("42 13 22 31");

        await Assert
            .That(Said(await session.PickOptionalFilters(before: 20), x => x.Id))
            .IsEqualTo("12 21 31 41");

        await Assert
            .That(Said(await session.PickOptionalFilters(before: 20, after: "closed"), x => x.Id))
            .IsEqualTo("21 31");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_follows_holds_for_the_chosen_rows(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(Said(await session.PickPage(1, 3), x => x.Id)).IsEqualTo("13 22 12");
        await Assert.That(Said(await session.PickReordered(), x => x.Id)).IsEqualTo("22 31 42 13");
        await Assert.That(Said(await session.PickAfterPage(), x => x.Id)).IsEqualTo("42 13");
        await Assert.That(Said(await session.PickTwice(), x => x.Id)).IsEqualTo("42 13");

        await Assert
            .That(Said(await session.PickDistinct(), x => x.Status))
            .IsEqualTo("closed open");

        await Assert
            .That(Said(await session.PickDistinctReordered(), x => x.Status))
            .IsEqualTo("closed open");
    }

    // They differ past the digits that a decimal of C# holds, so they are one key, as they are of a 'group'.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_computed_Decimal_is_the_key_that_it_is_in_a_group(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAsync(session, 51, 1, 1, since: 1, 1m, paid: true, "exact");
        await AddAsync(session, 52, 1, 1, since: 2, 1.0000000000000001m, paid: true, "exact");

        await Assert.That(Said(await session.GroupByComputedDecimal(), x => x.Rows)).IsEqualTo("2");

        await Assert.That(Said(await session.PickByComputedDecimal(), x => x.Id)).IsEqualTo("51");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_Bool_orders_the_rows_of_each_key(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(Said(await session.PickPaidFirst(), x => x.Id)).IsEqualTo("41 11 21 31");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_chosen_rows_bring_their_collections(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var all = await session.PickWithLabels();
        var page = await session.PickPageWithLabels(2);

        await Assert
            .That(Said(all, x => $"{x.Id}:{string.Join(",", x.Labels)}"))
            .IsEqualTo("42: 13:a,b 22:d 31:");

        await Assert
            .That(
                Said(page, x => $"{x.Id}:{string.Join(",", x.Labels.Select(l => l.Text).Order())}")
            )
            .IsEqualTo("42: 13:a,b");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task In_parentheses_the_keys_are_those_of_the_rows_of_the_owner(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var products = await session.PickOfEachProduct();

        await Assert
            .That(Said(products, x => string.Join(",", x.Latest.Select(p => p.Id))))
            .IsEqualTo("13,12 22,21 31");

        await Assert.That(Said(products, x => x.Kinds)).IsEqualTo("2 2 1");
        await Assert.That(Said(products, x => x.Statuses)).IsEqualTo("2 2 1");

        await Assert
            .That(Said(products, x => x.Greatest?.ToString("0.#", CultureInfo.InvariantCulture)))
            .IsEqualTo("4 10 4");

        await Assert
            .That(Said(products, x => x.Total.ToString("0.#", CultureInfo.InvariantCulture)))
            .IsEqualTo("12.5 12 4");

        await Assert.That(Said(products, x => x.AnyOpen)).IsEqualTo("False True False");
        await Assert.That(Said(products, x => x.AllPaid)).IsEqualTo("False True False");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Groups_are_chosen_by_what_they_add_up_to(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var top = await session.PickTopStatusOfEachProduct();
        var paged = await session.PickTopStatusPaged(5m);

        await Assert
            .That(
                Said(
                    top,
                    x =>
                        FormattableString.Invariant(
                            $"{x.Product?.Id}:{x.Status}:{x.Total:0.#}:{x.Rows}"
                        )
                )
            )
            .IsEqualTo(":open:15:2 2:closed:10:1 1:closed:9.5:1 3:closed:4:1");

        await Assert
            .That(Said(paged, x => FormattableString.Invariant($"{x.Status}:{x.Total:0.#}")))
            .IsEqualTo("open:15 closed:10");
    }

    [Test]
    public async Task A_row_that_a_policy_hides_takes_no_place_of_its_key()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await school.SeedAsync();

        await using (var south = await school.OpenAsync(IsolatedSchool.South))
        {
            await south.IsolatedAddPupil(102, "newer", 10);
        }

        await using var north = await school.OpenAsync(IsolatedSchool.North);
        var picked = await north.IsolatedPickedPupils();

        await Assert.That(Said(picked, x => x.Id)).IsEqualTo("1");
    }
}
