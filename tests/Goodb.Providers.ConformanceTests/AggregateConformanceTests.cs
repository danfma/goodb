using System.Globalization;
using Goodb.Providers.ConformanceTests.Schema.Store;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary><c>Any</c>, <c>All</c>, <c>Count</c>, <c>Sum</c>, <c>Average</c>, <c>Min</c> and <c>Max</c> (026).</summary>
public sealed class AggregateConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Nulls_of_a_distinct_collection_are_ordered_as_in_any_other(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var row = await session.DistinctCodesWithNull().SingleAsync();

        await Assert.That(Written(row.Up)).IsEqualTo("-,A,B");
        await Assert.That(Written(row.Down)).IsEqualTo("B,A,-");
        await Assert.That(Written(row.Free)).IsEqualTo("-,A,B");
        await Assert.That(Written(row.Tied.Select(x => x.Code))).IsEqualTo("-,A,B");

        static string Written(IEnumerable<string?> codes) =>
            string.Join(",", codes.Select(x => x ?? "-"));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Distinct_values_written_as_members_are_counted(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.DistinctMembers().ToListAsync();

        await Assert
            .That(string.Join(";", rows.Select(x => $"{x.Id}:{x.Codes}:{x.Any}")))
            .IsEqualTo("1:3:True;2:1:True;3:0:False");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Distinct_values_written_as_a_shape_are_counted(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.DistinctShapes().ToListAsync();

        await Assert
            .That(
                string.Join(";", rows.Select(x => $"{x.Id}:{x.Codes}:{x.Any}:{x.Named}:{x.Halves}"))
            )
            .IsEqualTo("1:3:True:3:2;2:1:True:1:1;3:0:False:0:0");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Distinct_values_written_in_parentheses_are_counted(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.DistinctInParentheses().ToListAsync();

        await Assert
            .That(string.Join(";", rows.Select(x => $"{x.Id}:{x.Codes}:{x.Parities}")))
            .IsEqualTo("1:3:2;2:1:1;3:0:0");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_aggregate_of_the_rows_of_a_collection(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.Totals().ToListAsync();

        var written = rows.Select(x =>
            FormattableString.Invariant(
                $"{x.Name} {x.Orders} {x.Cheap} {x.Spent:0.############} {x.Items} {x.Mean:0.############} {x.Units} {x.Least:0.##} {x.Most:0.##} {x.First:MM-dd} {x.LastCode} {x.Any} {x.AnyCheap} {x.AllCoded}"
            )
        );

        // The mean of 10.10, 20.20, 0.30 and 0.10 is exact; a whole number averages to a Double.
        await Assert
            .That(string.Join("|", written))
            .IsEqualTo(
                "ada 4 2 30.7 11 7.675 2.75 0.1 20.2 01-01 B True True False"
                    + "|bob 1 0 100 4 100 4 100 100 01-15 Z True False False"
                    + "|cyd 0 0 0 0       False False True"
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Aggregates_filter_and_order_the_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var spent = await session.LimitSpent().ToListAsync();

        // Ada spent 30.70 of 100.50; Bob spent more than the limit of 10, and Cyd has no order.
        await Assert
            .That(
                string.Join(
                    "|",
                    spent.Select(x =>
                        FormattableString.Invariant($"{x.Name} {x.Spent:0.##} {x.Left:0.##}")
                    )
                )
            )
            .IsEqualTo("ada 30.7 69.8");

        // A filter over the children keeps each parent once.
        var busy = await session.ByCount(1).ToListAsync();

        await Assert.That(string.Join(",", busy.Select(x => x.Name))).IsEqualTo("ada,bob");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Values_of_the_outer_row_pages_and_distinct_rows_are_aggregated(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.OuterValues().ToListAsync();

        var written = rows.Select(x =>
            FormattableString.Invariant(
                $"{x.Id} {x.Limits:0.##} {x.Ones} {x.TopTwo:0.##} {x.TopTwoLarge} {x.Codes} {x.Days}"
            )
        );

        // Ada's codes are A, B, A and none, which distinct keeps as one value.
        await Assert
            .That(string.Join("|", written))
            .IsEqualTo("1 402 4 30.3 1 3 6|2 10 1 100 1 1 5|3 0 0 0 0 0 ");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Distinct_rows_and_a_page_ordered_by_a_count(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var codes = await session.CodesUsed().ToListAsync();

        await Assert.That(string.Join(",", codes.Select(x => x.Code))).IsEqualTo("A,B,Z");

        var page = await session.PageOfTotals(2).ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    page.Select(x => $"{x.Name} {x.N} {x.Twice} {string.Join(",", x.Recent)}")
                )
            )
            .IsEqualTo("ada 4 8 1,2,3,5|bob 1 2 4");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task All_with_distinct_and_paging_slices_distinct_values(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.AllDistinctPaged().ToListAsync();

        // Ada has totals [10.10, 20.20, 0.30, 0.10], so distinct (total > 15) is [false, true]:
        // take 1 -> [false] (False), skip 1 take 1 -> [true] (True).
        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x => $"{x.Id}:{x.FirstDistinctLarge}:{x.SecondDistinctLarge}")
                )
            )
            .IsEqualTo("1:False:True|2:True:True|3:True:True");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Paged_let_collection_keeps_inner_page_under_outer_skip_and_take(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.PagedLetAggregates().ToListAsync();

        // Ada's top 2 totals are [20.20 (B), 10.10 (A)]: take 5 still yields 2 rows; skip 1 yields [10.10];
        // distinct codes over top 2 yields 2 (B, A) rather than all 3 (B, A, null).
        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x =>
                        FormattableString.Invariant(
                            $"{x.Id}:{x.Capped}:{x.SecondTotal:0.##}:{x.DistinctCodes}"
                        )
                    )
                )
            )
            .IsEqualTo("1:2:10.1:2|2:1:0:1|3:0:0:0");
    }
}
