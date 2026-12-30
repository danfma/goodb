using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Grouping;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Items;
using Goodb.Providers.ConformanceTests.Schema.TablePairs;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>User-owned target record for grouped <c>select { … } into</c> conformance.</summary>
public sealed record ShopSummary(ShopKey Shop, decimal Revenue, int Orders);

/// <summary>Feature 087 Part 2: <c>group … by … into g</c> and aggregates over groups on PostgreSQL and SQLite.</summary>
public sealed class GroupByConformanceTests
{
    private static readonly DateOnly Day1 = new(2026, 3, 1);

    private static readonly DateOnly Day2 = new(2026, 3, 10);

    private static readonly DateOnly Day3 = new(2026, 3, 20);

    private static readonly DateTime MomentUtc = new(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime MomentSameUtc = new DateTimeOffset(
        2026,
        3,
        10,
        14,
        0,
        0,
        TimeSpan.FromHours(2)
    ).UtcDateTime;

    private static readonly DateTime MomentLater = new(2026, 3, 11, 8, 30, 0, DateTimeKind.Utc);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Headline_sales_by_shop_filters_groups_and_counts_distinct_buyers(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var rows = await session.SalesByShop(since: Day2, min_orders: 1);

        // Shop 1: 3 orders, 2 paid, 2 distinct paid buyers (10, 20), revenue 82.
        // Shop 2: 2 orders, 2 paid, 1 distinct paid buyer (10), revenue 50.
        // Shop 3 excluded by WHERE (Day1 < Day2).
        var text = string.Join(
            "|",
            rows.Select(x =>
                FormattableString.Invariant(
                    $"{x.Shop.Id}:{x.Revenue:0.##}:{x.Orders}:{x.Paid}:{x.Buyers}"
                )
            )
        );

        await Assert.That(text).IsEqualTo("1:82:3:2:2|2:50:2:2:1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Empty_table_returns_no_groups(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.SalesByShop(since: Day1, min_orders: 0);
        var summaries = await session.GroupedSummaryCounts();

        await Assert.That(rows.Count).IsEqualTo(0);
        await Assert.That(summaries.Shops).IsEqualTo(0);
        await Assert.That(summaries.BusyShops).IsEqualTo(0);
        await Assert.That(summaries.TotalAcrossShops).IsEqualTo(0m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Every_aggregate_over_a_group_matches_026_null_and_empty_semantics(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var rows = await session.AggregatesByStatus();

        // draft: 1 row (shop 1, total 80, flag null, tag "vip")
        //   any_big=True, all_flagged=False (NULL -> not true!), all_huge_flagged=True (empty!),
        //   sum_huge=0, avg_total=80, avg_huge=null, min=80, max=80, min_huge=null,
        //   distinct_tags=1 ("vip"), non_null_tags=1, distinct_pairs=1 ((1, 80))
        // paid: 5 rows -> totals 1.0, 1.00, 25.0, 25.0, 100.0 (sum 152, avg 30.4)
        //   flags [true, true, true, false, true] -> all_flagged=False
        //   tags ["vip", null, "web", "web", null] -> distinct_tags=3 (vip, web, null), non_null_tags=2
        //   pairs: (1, 1.0), (1, 1.00) -> merge to 1!; (2, 25), (2, 25) -> 1; (3, 100) -> 1 => total 3!
        //   zones: (1, 1.0), (1, 1.00) -> 1!; (2, 2.5) -> 1; null (x2) -> 1 => total 3!
        var text = string.Join(
            "|",
            rows.Select(x =>
                FormattableString.Invariant(
                    $"{x.Status}:{x.N}:{x.AnyBig}:{x.AllFlagged}:{x.AllHugeFlagged}:{x.SumHuge:0.##}:{x.AvgTotal:0.############}:{(x.AvgHuge is null ? "-" : x.AvgHuge.Value.ToString("0.##", CultureInfo.InvariantCulture))}:{x.MinTotal:0.##}:{x.MaxTotal:0.##}:{(x.MinHuge is null ? "-" : x.MinHuge.Value.ToString("0.##", CultureInfo.InvariantCulture))}:{x.DistinctTags}:{x.NonNullTags}:{x.DistinctPairs}:{x.DistinctZones}"
                )
            )
        );

        await Assert
            .That(text)
            .IsEqualTo(
                "draft:1:True:False:True:0:80:-:80:80:-:1:1:1:1"
                    + "|paid:5:True:False:True:0:30.4:-:1:100:-:3:2:3:3"
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Null_keys_and_composite_nullable_reference_keys_form_their_own_groups(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var byTag = await session.GroupsByNullableTag();

        // NULL sorts first in ascending order (016): null (sales 2 & 6 -> 101), "vip" (1 & 3 -> 81), "web" (4 & 5 -> 50).
        var tagText = string.Join(
            "|",
            byTag.Select(x => FormattableString.Invariant($"{x.Tag ?? "-"}:{x.N}:{x.Total:0.##}"))
        );

        await Assert.That(tagText).IsEqualTo("-:2:101|vip:2:81|web:2:50");

        var byZone = await session.GroupsByNullableZone();

        // null zone: 3 rows (sales 3, 5, 6 -> 205); zone (1, 1.0) & (1, 1.00): 2 rows (total 2); zone (2, 2.5): 1 row (total 25).
        var zoneText = string.Join(
            "|",
            byZone.Select(x =>
                FormattableString.Invariant(
                    $"{(x.Zone is { } z ? FormattableString.Invariant($"{z.Region},{z.Tier:0.#}") : "null")}:{x.HasZone}:{x.N}:{x.Total:0.##}"
                )
            )
        );

        await Assert.That(zoneText).IsEqualTo("null:False:3:205|1,1:True:2:2|2,2.5:True:1:25");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Optional_when_filters_work_before_and_after_group(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var all = await session.OptionalFilteredGroups();
        var paidOnly = await session.OptionalFilteredGroups(status: "paid");
        var paidHigh = await session.OptionalFilteredGroups(status: "paid", min_revenue: 60m);

        await Assert.That(Format(all)).IsEqualTo("1:82:3|2:50:2|3:100:1");
        await Assert.That(Format(paidOnly)).IsEqualTo("1:2:2|2:50:2|3:100:1");
        await Assert.That(Format(paidHigh)).IsEqualTo("3:100:1");

        static string Format(IReadOnlyList<OptionalFilteredGroupsResult> items) =>
            string.Join(
                "|",
                items.Select(x =>
                    FormattableString.Invariant($"{x.Shop.Id}:{x.Revenue:0.##}:{x.N}")
                )
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Page_of_groups_post_page_clauses_and_distinct_groups_work(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        // Revenues: shop 3 (100, 1), shop 1 (82, 3), shop 2 (50, 2). Skip 1 take 2 -> shop 1, shop 2.
        var page = new List<ShopSummary>();

        await foreach (var item in session.PagedShopSummaries(skip_n: 1, take_n: 2))
        {
            page.Add(item);
        }

        var pageText = string.Join(
            "|",
            page.Select(x =>
                FormattableString.Invariant($"{x.Shop.Id}:{x.Revenue:0.##}:{x.Orders}")
            )
        );

        await Assert.That(pageText).IsEqualTo("1:82:3|2:50:2");

        // Top 2 by revenue (shop 3 = 100, shop 1 = 82), then filter >= 90 and re-order by shop -> shop 3 only.
        var filtered = await session.PostPageFilteredShops(take_n: 2, min_revenue: 90m);

        await Assert
            .That(
                string.Join(
                    "|",
                    filtered.Select(x =>
                        FormattableString.Invariant($"{x.Shop.Id}:{x.Revenue:0.##}")
                    )
                )
            )
            .IsEqualTo("3:100");

        var distinctSizes = await session.DistinctGroupSizes();

        await Assert.That(string.Join(",", distinctSizes.Select(x => x.N))).IsEqualTo("1,2,3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Left_join_and_two_alias_shape_with_pre_group_let_group_correctly(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var deliveries = await session.DeliveriesByShop();

        // north: sale 1 x2 deliveries (dhl, ups), sale 2 x1 delivery (null carrier), sale 3 x0 -> 4 joined rows, 3 delivered, 2 carriers.
        // south: sale 4 x1 delivery (dhl), sale 5 x0 -> 2 joined rows, 1 delivered, 1 carrier.
        // west: sale 6 x0 -> 1 joined row, 0 delivered, 0 carriers.
        var deliveryText = string.Join(
            "|",
            deliveries.Select(x => $"{x.Shop}:{x.Sales}:{x.Delivered}:{x.Carriers}")
        );

        await Assert.That(deliveryText).IsEqualTo("north:4:3:2|south:2:1:1|west:1:0:0");

        var weighted = await session.WeightedByShop();

        // north: sale 1: net=2*1=2, rate=1 => 2; sale 2: net=3*1=3, rate=1.25 => 3.75; sale 3: net=80*1=80, rate=1 => 80 -> sum 85.75, max_net 80
        // south: sale 4: net=50, rate=1.25 => 62.5; sale 5: net=25, rate=1 => 25 -> sum 87.5, max_net 50
        // west: sale 6: net=100, rate=1 => 100 -> sum 100, max_net 100
        var weightedText = string.Join(
            "|",
            weighted.Select(x =>
                FormattableString.Invariant($"{x.Shop}:{x.Weighted:0.##}:{x.MaxNet:0.##}")
            )
        );

        await Assert.That(weightedText).IsEqualTo("north:85.75:80|south:87.5:50|west:100:100");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Decimal_scale_differences_computed_decimal_keys_and_instants_merge_identically(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        // 1.0 and 1.00 merge into a single group (n=2, qty=2+3=5); 25.0 merges (n=2, qty=3).
        var byDecimal = await session.GroupsByDecimalKey();

        var decimalText = string.Join(
            "|",
            byDecimal.Select(x => FormattableString.Invariant($"{x.Total:0.##}:{x.N}:{x.Qty}"))
        );

        await Assert.That(decimalText).IsEqualTo("1:2:5|25:2:3|80:1:1|100:1:1");

        // Computed Decimal key: 1.0 - 0.50 = 0.5 and 1.00 - 0.50 = 0.5 merge into one group.
        var byComputed = await session.GroupsByComputedDecimalKey(0.50m);

        var computedText = string.Join(
            "|",
            byComputed.Select(x => FormattableString.Invariant($"{x.Shifted:0.##}:{x.N}"))
        );

        await Assert.That(computedText).IsEqualTo("0.5:2|24.5:2|79.5:1|99.5:1");

        // DateTime key: MomentUtc (12:00Z) and MomentPlusTwo (14:00+02:00) are the same UTC instant -> 3 rows (sales 1, 2, 4);
        // MomentLater -> 3 rows (sales 3, 5, 6).
        var byInstant = await session.GroupsByInstantKey();

        var instantText = string.Join(
            "|",
            byInstant.Select(x => $"{x.PlacedAt.ToUniversalTime():yyyy-MM-dd HH:mm}:{x.N}")
        );

        await Assert.That(instantText).IsEqualTo("2026-03-10 12:00:3|2026-03-11 08:30:3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Parenthesized_grouped_subqueries_work_as_aggregates_and_collection_members(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var summary = await session.GroupedSummaryCounts();

        await Assert.That(summary.Shops).IsEqualTo(3);
        await Assert.That(summary.BusyShops).IsEqualTo(2);
        await Assert.That(summary.TotalAcrossShops).IsEqualTo(232m);
        await Assert.That(summary.TopTwoBusy).IsTrue();
        await Assert.That(summary.AllBusy).IsFalse();

        var navigated = await session.GroupsByNavigatedComputedKey();

        await Assert
            .That(string.Join("|", navigated.Select(x => $"{x.ShopUpper}:{x.N}")))
            .IsEqualTo("NORTH:3|SOUTH:2|WEST:1");

        var withNames = await session.TopShopsWithNames();

        await Assert
            .That(
                string.Join(
                    "|",
                    withNames.Select(x => $"{x.Shop.Id}:{x.N}:{string.Join(",", x.Names)}")
                )
            )
            .IsEqualTo("1:3:north|2:2:south");

        var buyers = await session.BuyersWithStatusBreakdown();

        // ada (10): draft(1, 80), paid(3, 1+25+25=51); bob (20): paid(1, 1); cyd (30): paid(1, 100).
        var buyerText = string.Join(
            "|",
            buyers.Select(b =>
                b.Name
                + "="
                + string.Join(
                    ",",
                    b.ByStatus.Select(s =>
                        FormattableString.Invariant($"{s.Status}:{s.N}:{s.Total:0.##}")
                    )
                )
            )
        );

        await Assert
            .That(buyerText)
            .IsEqualTo("ada=draft:1:80,paid:3:51|bob=paid:1:1|cyd=paid:1:100");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Grouped_query_collection_reading_post_group_aggregate_matches_on_both_databases(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var rows = await session.ShopsWithTopSales();

        var text = string.Join(
            "|",
            rows.Select(x =>
                FormattableString.Invariant(
                    $"{x.Shop.Id}:{x.MaxTotal:0.#}:{string.Join(",", x.TopSaleIds)}"
                )
            )
        );

        await Assert.That(text).IsEqualTo("1:80:3|2:25:4,5|3:100:6");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Pre_group_let_subquery_captured_in_group_shape_matches_on_both_databases(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var rows = await session.DeliveriesCountedBeforeGroup();

        var text = string.Join("|", rows.Select(x => $"{x.Shop.Id}:{x.TotalDeliveries}"));

        await Assert.That(text).IsEqualTo("1:3|2:1|3:0");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Layered_aggregates_over_grouped_let_collections_match_on_both_databases(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var summary = await session.LayeredGroupedTotals();

        await Assert.That(summary.UnderNinetyMax).IsEqualTo(82m);
        await Assert.That(summary.AtLeastEighty).IsEqualTo(2);
        await Assert.That(summary.TopTwoMin).IsEqualTo(82m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Composite_key_group_parts_are_readable_on_both_databases(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var rows = await session.GroupsByNullableZoneParts();

        // Zone (1, 1.0) & (1, 1.00) merge into 1 group (2 sales, total 2); null zone has 3 sales (total 205);
        // Zone (2, 2.5) has 1 sale (total 25).
        var text = string.Join(
            "|",
            rows.Select(x =>
                FormattableString.Invariant(
                    $"{(x.Region?.ToString(CultureInfo.InvariantCulture) ?? "null")},{(x.Tier.HasValue ? x.Tier.Value.ToString("0.#", CultureInfo.InvariantCulture) : "null")}:{x.N}:{x.Total:0.#}"
                )
            )
        );

        await Assert.That(text).IsEqualTo("null,null:3:205|1,1:2:2|2,2.5:1:25");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Bytes_grouping_key_and_distinct_count_match_on_both_databases(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddGroupingBlob(1, "a", [1, 2, 3]);
        await session.AddGroupingBlob(2, "a", [1, 2, 3]);
        await session.AddGroupingBlob(3, "a", []);
        await session.AddGroupingBlob(4, "a", null);
        await session.AddGroupingBlob(5, "b", []);
        await session.AddGroupingBlob(6, "b", [4, 5]);

        var byBytes = await session.GroupsByBytesKey();

        // [1,2,3] appears twice (ids 1,2), [] appears twice (ids 3,5), null appears once (id 4), [4,5] once (id 6).
        var text = string.Join(
            "|",
            byBytes.Select(x =>
                $"{(x.Payload is null ? "null" : Convert.ToHexString(x.Payload))}:{x.N}"
            )
        );

        await Assert.That(text).IsEqualTo("010203:2|:2|null:1|0405:1");

        var distinctByBucket = await session.DistinctBytesByBucket();

        // Bucket 'a' has [1,2,3] (x2), [], and null -> 3 distinct values (including null).
        // Bucket 'b' has [] and [4,5] -> 2 distinct values.
        var distinctText = string.Join(
            "|",
            distinctByBucket.Select(x => $"{x.Bucket}:{x.DistinctPayloads}")
        );

        await Assert.That(distinctText).IsEqualTo("a:3|b:2");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Post_page_aggregates_computed_decimal_parameterized_key_and_empty_left_join_match_on_both_databases(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);
        await session.AddGroupingShop(4, "empty");

        // First 2 shops ordered ascending are shop 1 (3 sales) and shop 2 (2 sales); >= 3 keeps only shop 1.
        var afterPage = await session.FilteredAfterGroupPage();

        await Assert
            .That(afterPage.Select(x => (x.Shop.Id, x.N)).ToArray())
            .IsEquivalentTo([(1, 3)]);

        // First 3 shops are 1, 2, 3; filtering >= 2 and taking 1 yields shop 2 (2 sales).
        var twoStage = await session.TwoStagePagedGroups();

        await Assert
            .That(twoStage.Select(x => (x.Shop.Id, x.N)).ToArray())
            .IsEquivalentTo([(2, 2)]);

        // Totals: 1.0 & 1.00 -> 2.0 (2 sales), 25.0 (x2) -> 50.0 (2 sales), 80.0 -> 160.0 (1), 100.0 -> 200.0 (1).
        var doubled = await session.ComputedDecimalDoubledGroups();

        var doubledText = string.Join(
            "|",
            doubled.Select(x => FormattableString.Invariant($"{x.Doubled:0.#}:{x.Sales}"))
        );

        await Assert.That(doubledText).IsEqualTo("2:2|50:2|160:1|200:1");

        // Sale ids 1..6 divided by 2 -> buckets 0 (id 1: 1), 1 (ids 2,3: 2), 2 (ids 4,5: 2), 3 (id 6: 1).
        var allBuckets = await session.ParameterizedKeyConditionalHaving(divisor: 2);
        var bigBuckets = await session.ParameterizedKeyConditionalHaving(divisor: 2, min_orders: 2);

        await Assert
            .That(allBuckets.Select(x => (x.Bucket, x.N)).ToArray())
            .IsEquivalentTo([(0, 1), (1, 2), (2, 2), (3, 1)]);

        await Assert
            .That(bigBuckets.Select(x => (x.Bucket, x.N)).ToArray())
            .IsEquivalentTo([(1, 2), (2, 2)]);

        var byShop = await session.LeftJoinFromShopWithEmpty();

        var shopText = string.Join(
            "|",
            byShop.Select(x =>
                FormattableString.Invariant(
                    $"{x.ShopId}:{x.Name}:{x.Sales}:{x.Revenue:0.#}:{x.DoubledSum:0.#}"
                )
            )
        );

        await Assert
            .That(shopText)
            .IsEqualTo("1:north:3:82:164|2:south:2:50:100|3:west:1:100:200|4:empty:0:0:0");

        var navigated = await session.ShopsWithNavigatedGroupFilter();

        var navText = string.Join(
            "|",
            navigated.Select(x => $"{x.Shop.Id}:{string.Join(",", x.NorthSaleIds)}")
        );

        await Assert.That(navText).IsEqualTo("1:1,2,3|2:|3:");
    }

    [Test]
    public async Task Grouped_query_respects_row_level_security_policies_on_postgresql()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await school.SeedAsync();

        // Owner bypasses RLS and sees both tenants' marks for grade 8 (2 marks across 2 pupils).
        var allMarks = await school.RowsAsOwnerAsync(
            "SELECT grade, count(*) FROM isolation.mark GROUP BY grade ORDER BY grade"
        );

        await Assert.That(allMarks).IsEquivalentTo(["8 2"]);

        // Each tenant sees only its own mark in the grouped query (1 mark, 1 pupil).
        await using (var north = await school.OpenAsync(IsolatedSchool.North))
        {
            var rows = new List<IsolatedMarksByGradeResult>();

            await foreach (var row in north.IsolatedMarksByGrade())
            {
                rows.Add(row);
            }

            var rowSingle = rows.Single();

            await Assert.That(rowSingle.Grade).IsEqualTo(8);
            await Assert.That(rowSingle.Marks).IsEqualTo(1);
            await Assert.That(rowSingle.Pupils).IsEqualTo(1);

            var byPupil = await north.IsolatedMarksByPupil();
            var pupilRow = byPupil.Single();

            await Assert.That(pupilRow.Pupil).IsEqualTo(new PupilKey(1));
            await Assert.That(pupilRow.Marks).IsEqualTo(1);
            await Assert.That(pupilRow.GradeSum).IsEqualTo(8);
        }

        await using (var south = await school.OpenAsync(IsolatedSchool.South))
        {
            await south.IsolatedAddMark(102, pupil: 101, lesson: 101, grade: 9);

            var rows = new List<IsolatedMarksByGradeResult>();

            await foreach (var row in south.IsolatedMarksByGrade())
            {
                rows.Add(row);
            }

            await Assert.That(rows.Count).IsEqualTo(2);
            await Assert.That(rows[0].Grade).IsEqualTo(8);
            await Assert.That(rows[0].Marks).IsEqualTo(1);
            await Assert.That(rows[1].Grade).IsEqualTo(9);
            await Assert.That(rows[1].Marks).IsEqualTo(1);

            var byPupil = await south.IsolatedMarksByPupil();
            var pupilRow = byPupil.Single();

            await Assert.That(pupilRow.Pupil).IsEqualTo(new PupilKey(101));
            await Assert.That(pupilRow.Marks).IsEqualTo(2);
            await Assert.That(pupilRow.GradeSum).IsEqualTo(17);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Scalar_and_existence_subqueries_in_select_hoist_group_aggregates(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var rows = await session.ShopsWithScalarGroupAggregateSubquery();

        await Assert.That(rows.Count).IsEqualTo(3);

        // Shop 1: 3 sales, name="north" -> busy_sales=3, is_north=true, sum_group_counts=3*3=9
        await Assert.That(rows[0].Shop).IsEqualTo(new ShopKey(1));
        await Assert.That(rows[0].BusySales).IsEqualTo(3);
        await Assert.That(rows[0].IsNorth).IsTrue();
        await Assert.That(rows[0].SumGroupCounts).IsEqualTo(9);

        // Shop 2: 2 sales, name="south" -> busy_sales=2, is_north=false, sum_group_counts=2*2=4
        await Assert.That(rows[1].Shop).IsEqualTo(new ShopKey(2));
        await Assert.That(rows[1].BusySales).IsEqualTo(2);
        await Assert.That(rows[1].IsNorth).IsFalse();
        await Assert.That(rows[1].SumGroupCounts).IsEqualTo(4);

        // Shop 3: 1 sale, name="west" -> busy_sales=0, is_north=false, sum_group_counts=1*1=1
        await Assert.That(rows[2].Shop).IsEqualTo(new ShopKey(3));
        await Assert.That(rows[2].BusySales).IsEqualTo(0);
        await Assert.That(rows[2].IsNorth).IsFalse();
        await Assert.That(rows[2].SumGroupCounts).IsEqualTo(1);

        // Closed grouped stage exporting let busy = count(... && count(g) >= 2) across take 3 + where busy > 0.
        var pagedBusy = await session.PagedBusyViaLetSubquery();

        await Assert
            .That(pagedBusy.Select(x => (x.Shop.Id, x.BusyCount)).ToArray())
            .IsEquivalentTo([(1, 3), (2, 2)]);

        // Unpaged all(...) over grouped query with scalar subquery reading count(g).
        var allResult = await session.AllGroupsScalarSubquery();

        await Assert.That(allResult.AllHaveSales).IsTrue();
        await Assert.That(allResult.AllBusy).IsFalse();

        // Shop 1 and Shop 2 both produce (paid_count=2, is_busy=true); Shop 3 produces (1, false).
        // DISTINCT must run before LIMIT 2 so both distinct pairs are returned.
        var distinctPaged = await session.DistinctPagedScalarSubquery();

        await Assert
            .That(distinctPaged.Select(x => (x.PaidCount, x.IsBusy)).ToArray())
            .IsEquivalentTo([(2, true), (1, false)]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Fitted_decimal_aggregates_compute_exact_values_across_clauses_and_subqueries(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var expectedShop1Ticket = Math.Round(82m / 3m, 12, MidpointRounding.AwayFromZero);

        // Shop 3: ticket 100 (1 row), flat_sum 1.5, all flagged -> cond_all = 1.5*1 = 1.5, ends_p=false
        // Shop 1: ticket 82/3 ~= 27.333... (3 rows), flat_sum 4.5, not all flagged -> cond_all = 5.5, ends_p=true
        // Shop 2: ticket 25 (2 rows), flat_sum 3.0, not all flagged -> cond_all = 4.0, ends_p=false
        var rows = await session.GroupedFittedDecimalAggregates(rate: 1.5m, threshold: 25m);

        await Assert.That(rows.Count).IsEqualTo(3);

        await Assert.That(rows[0].Shop).IsEqualTo(new ShopKey(3));
        await Assert.That(rows[0].Ticket).IsEqualTo(100m);
        await Assert.That(rows[0].DirectTicket).IsEqualTo(100m);
        await Assert.That(rows[0].FlatSum).IsEqualTo(1.5m);
        await Assert.That(rows[0].FlatAvg).IsEqualTo(1.5m);
        await Assert.That(rows[0].FlatMin).IsEqualTo(1.5m);
        await Assert.That(rows[0].FlatMax).IsEqualTo(1.5m);
        await Assert.That(rows[0].CondAny).IsEqualTo(100m);
        await Assert.That(rows[0].CondAll).IsEqualTo(1.5m);
        await Assert.That(rows[0].EndsP).IsFalse();

        await Assert.That(rows[1].Shop).IsEqualTo(new ShopKey(1));
        await Assert.That(rows[1].Ticket).IsEqualTo(expectedShop1Ticket);
        await Assert.That(rows[1].DirectTicket).IsEqualTo(expectedShop1Ticket);
        await Assert.That(rows[1].FlatSum).IsEqualTo(4.5m);
        await Assert.That(rows[1].FlatAvg).IsEqualTo(1.5m);
        await Assert.That(rows[1].FlatMin).IsEqualTo(1.5m);
        await Assert.That(rows[1].FlatMax).IsEqualTo(4.5m);
        await Assert.That(rows[1].CondAny).IsEqualTo(expectedShop1Ticket);
        await Assert.That(rows[1].CondAll).IsEqualTo(5.5m);
        await Assert.That(rows[1].EndsP).IsTrue();

        await Assert.That(rows[2].Shop).IsEqualTo(new ShopKey(2));
        await Assert.That(rows[2].Ticket).IsEqualTo(25m);
        await Assert.That(rows[2].DirectTicket).IsEqualTo(25m);
        await Assert.That(rows[2].FlatSum).IsEqualTo(3.0m);
        await Assert.That(rows[2].FlatAvg).IsEqualTo(1.5m);
        await Assert.That(rows[2].FlatMin).IsEqualTo(1.5m);
        await Assert.That(rows[2].FlatMax).IsEqualTo(3.0m);
        await Assert.That(rows[2].CondAny).IsEqualTo(25m);
        await Assert.That(rows[2].CondAll).IsEqualTo(4.0m);
        await Assert.That(rows[2].EndsP).IsFalse();

        // Filter out Shop 2 (ticket 25 < 26) via post-group where.
        var high = await session.GroupedFittedDecimalAggregates(rate: 1.5m, threshold: 26m);

        await Assert.That(high.Select(x => x.Shop.Id).ToArray()).IsEquivalentTo([3, 1]);

        var nested = await session.GroupedFittedInNestedAndDistinct(rate: 1.5m);

        await Assert.That(nested.MaxTicket).IsEqualTo(100m);
        await Assert.That(nested.MaxFlat).IsEqualTo(4.5m);

        await Assert
            .That(nested.Shops.Select(x => (x.Shop.Id, x.Ticket, x.Flat)).ToArray())
            .IsEquivalentTo([(1, expectedShop1Ticket, 4.5m), (2, 25m, 3.0m), (3, 100m, 1.5m)]);

        await Assert
            .That(nested.DistinctTickets.Select(x => x.Ticket).ToArray())
            .IsEquivalentTo([100m, expectedShop1Ticket, 25m]);

        var postPage = await session.GroupedFittedPostPage(rate: 1.5m);

        await Assert
            .That(postPage.Select(x => (x.Shop.Id, x.Ticket, x.Flat)).ToArray())
            .IsEquivalentTo([(3, 100m, 1.5m), (1, expectedShop1Ticket, 4.5m)]);

        // Post-group WHERE with Decimal comparison, IN, and EndsWith over group aggregates:
        // Shop 1 has flat_sum=4.5 and tag="vip" (ends with "p"); Shop 2 has 3.0 but no "vip"; Shop 3 has 1.5 <= 2.0.
        var wrappedHaving = await session.GroupedHavingSubqueryWrappers(rate: 1.5m);

        await Assert
            .That(wrappedHaving.Select(x => (x.Shop.Id, x.FlatSum)).ToArray())
            .IsEquivalentTo([(1, 4.5m)]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_pages_after_group_with_collection_in_select_succeeds(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var rows = await session.TwoPagesWithCollection();

        await Assert.That(rows.Count).IsEqualTo(2);

        await Assert.That(rows[0].Shop).IsEqualTo(new ShopKey(1));
        await Assert.That(rows[0].C).IsEqualTo(3);
        await Assert.That(rows[0].SaleIds.ToArray()).IsEquivalentTo([1, 2]);

        await Assert.That(rows[1].Shop).IsEqualTo(new ShopKey(2));
        await Assert.That(rows[1].C).IsEqualTo(2);
        await Assert.That(rows[1].SaleIds.ToArray()).IsEquivalentTo([4, 5]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Table_collection_contains_with_navigated_sought_in_grouped_query_succeeds(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddCabinet(1);

        await session.AddDrawer(
            10,
            cabinet: 1,
            label: "top",
            things: new HashSet<string> { "top" }
        );

        await session.AddDrawer(
            11,
            cabinet: 1,
            label: "bottom",
            things: new HashSet<string> { "other" }
        );

        var rows = await session.GroupedTableContainsNavigatedSought();

        await Assert.That(rows.Count).IsEqualTo(2);

        // Drawer 10 has "top" in its things; Drawer 11 does not.
        await Assert.That(rows[0].Id).IsEqualTo(10);

        await Assert
            .That(rows[0].Groups.Select(x => (x.Label, x.HasTop, x.N)).ToArray())
            .IsEquivalentTo([("bottom", true, 1), ("top", true, 1)]);

        await Assert.That(rows[1].Id).IsEqualTo(11);

        await Assert
            .That(rows[1].Groups.Select(x => (x.Label, x.HasTop, x.N)).ToArray())
            .IsEquivalentTo([("bottom", false, 1), ("top", false, 1)]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Guarded_when_map_item_navigation_after_group_runs_on_both_databases(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var code1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var code2 = Guid.Parse("22222222-2222-2222-2222-222222222222");

        await session.AddWare(
            1,
            language: "en",
            day: Day1,
            code: code1,
            labels: new Dictionary<string, string>(),
            weights: new Dictionary<int, decimal>(),
            flags: new Dictionary<Guid, bool>(),
            seen: new Dictionary<DateOnly, DateTime>()
        );

        await session.AddWare(
            2,
            language: "pt",
            day: Day2,
            code: code2,
            labels: new Dictionary<string, string>(),
            weights: new Dictionary<int, decimal>(),
            flags: new Dictionary<Guid, bool>(),
            seen: new Dictionary<DateOnly, DateTime>()
        );

        await session.AddWareTitle(10, ware: 1, locale: "en", text: "Hello");
        await session.AddWareTitle(11, ware: 2, locale: "en", text: "Ola");

        var all = await session.GuardedWhenMapNavAfterGroup();
        var enOnly = await session.GuardedWhenMapNavAfterGroup(lang: "en");

        await Assert.That(all.Select(x => x.Id).ToArray()).IsEquivalentTo([1, 2]);
        await Assert.That(enOnly.Select(x => x.Id).ToArray()).IsEquivalentTo([1]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task When_guarded_decimal_aggregate_in_having_works_with_and_without_optional_param(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var allDecimal = await session.OptionalGuardedHavingDecimal();
        var paidDecimal = await session.OptionalGuardedHavingDecimal(status: "paid");
        var draftDecimal = await session.OptionalGuardedHavingDecimal(status: "draft");

        await Assert.That(allDecimal.Select(x => x.Shop.Id).ToArray()).IsEquivalentTo([1, 2, 3]);
        await Assert.That(paidDecimal.Select(x => x.Shop.Id).ToArray()).IsEquivalentTo([2, 3]);
        await Assert.That(draftDecimal.Select(x => x.Shop.Id).ToArray()).IsEquivalentTo([1]);

        var allFitted = await session.OptionalGuardedHavingFitted();
        var paidFitted = await session.OptionalGuardedHavingFitted(status: "paid");
        var draftFitted = await session.OptionalGuardedHavingFitted(status: "draft");

        await Assert.That(allFitted.Select(x => x.Shop.Id).ToArray()).IsEquivalentTo([1, 2, 3]);
        await Assert.That(paidFitted.Select(x => x.Shop.Id).ToArray()).IsEquivalentTo([2, 3]);
        await Assert.That(draftFitted.Select(x => x.Shop.Id).ToArray()).IsEquivalentTo([1]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Outer_paged_grouped_having_with_collection_in_select_succeeds(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var rows = await session.GroupedPagedOuterHavingWithCollection();

        await Assert.That(rows.Count).IsEqualTo(2);

        await Assert.That(rows[0].Shop).IsEqualTo(new ShopKey(1));

        await Assert
            .That(rows[0].Ticket)
            .IsEqualTo(Math.Round(82m / 3m, 12, MidpointRounding.AwayFromZero));

        await Assert.That(rows[0].SaleIds.ToArray()).IsEquivalentTo([1, 2, 3]);

        await Assert.That(rows[1].Shop).IsEqualTo(new ShopKey(2));
        await Assert.That(rows[1].Ticket).IsEqualTo(25m);
        await Assert.That(rows[1].SaleIds.ToArray()).IsEquivalentTo([4, 5]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Sealed_grouped_projection_alias_matching_root_column_does_not_shadow_key(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var rows = await session.GroupedAliasCollidingWithRootColumn();

        await Assert.That(rows.Count).IsEqualTo(2);

        await Assert.That(rows[0].Key).IsEqualTo("draft");
        await Assert.That(rows[0].Status).IsEqualTo(1);
        await Assert.That(rows[0].Ticket).IsEqualTo(80m);

        await Assert.That(rows[1].Key).IsEqualTo("paid");
        await Assert.That(rows[1].Status).IsEqualTo(5);
        await Assert.That(rows[1].Ticket).IsEqualTo(30.4m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Json_value_extraction_over_group_aggregate_evaluates_real_group_count(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var rows = await session.GroupedJsonValueOverAggregate(
            a: """{"k":"many"}""",
            b: """{"k":"one"}"""
        );

        await Assert.That(rows.Count).IsEqualTo(3);

        await Assert.That(rows[0].Shop).IsEqualTo(new ShopKey(1));
        await Assert.That(rows[0].N).IsEqualTo(3);
        await Assert.That(rows[0].Label).IsEqualTo("many");

        await Assert.That(rows[1].Shop).IsEqualTo(new ShopKey(2));
        await Assert.That(rows[1].N).IsEqualTo(2);
        await Assert.That(rows[1].Label).IsEqualTo("many");

        await Assert.That(rows[2].Shop).IsEqualTo(new ShopKey(3));
        await Assert.That(rows[2].N).IsEqualTo(1);
        await Assert.That(rows[2].Label).IsEqualTo("one");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Post_page_collection_let_reading_pre_page_group_let_succeeds(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var rows = await session.PostPageCollectionLetReadingPrePageGroupLet();

        await Assert.That(rows.Count).IsEqualTo(2);

        await Assert.That(rows[0].Shop).IsEqualTo(new ShopKey(1));
        await Assert.That(rows[0].Total).IsEqualTo(82m);
        await Assert.That(rows[0].HigherSales.ToArray()).IsEquivalentTo([6]);

        await Assert.That(rows[1].Shop).IsEqualTo(new ShopKey(2));
        await Assert.That(rows[1].Total).IsEqualTo(50m);
        await Assert.That(rows[1].HigherSales.ToArray()).IsEquivalentTo([3, 6]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task All_shared_optional_composite_reference_collapses_absent_rows_into_one_null_group(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddGroupingZone(1, 1.0m);

        // Three distinct partial-null combinations all represent an absent Zone reference -> one null group (n=3, total=60).
        await session.AddGroupingSharedZoneEntry(1, region: 1, tier: null, amount: 10m);
        await session.AddGroupingSharedZoneEntry(2, region: 2, tier: null, amount: 20m);
        await session.AddGroupingSharedZoneEntry(3, region: null, tier: 1.0m, amount: 30m);

        // Two present rows with differing Decimal scales -> one (1, 1.0) group (n=2, total=45).
        await session.AddGroupingSharedZoneEntry(4, region: 1, tier: 1.0m, amount: 40m);
        await session.AddGroupingSharedZoneEntry(5, region: 1, tier: 1.00m, amount: 5m);

        var rows = await session.GroupsByAllSharedOptionalZone();

        var text = string.Join(
            "|",
            rows.Select(x =>
                FormattableString.Invariant(
                    $"{(x.Zone is { } z ? FormattableString.Invariant($"{z.Region},{z.Tier:0.#}") : "null")}:{x.IsNull}:{x.N}:{x.Total:0.##}"
                )
            )
        );

        await Assert.That(text).IsEqualTo("null:True:3:60|1,1:False:2:45");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Reference_inside_a_group_key_leaves_out_the_other_columns_of_the_outer_key(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddGroupingAgency(1, tenant_id: 7);
        await session.AddGroupingAgency(2, tenant_id: 8);
        await session.AddGroupingContract(tenant_id: 7, agency: 1, no: 1);
        await session.AddGroupingContract(tenant_id: 8, agency: 2, no: 2);
        await session.AddGroupingInvoice(1, tenant_id: 7, agency: 1, no: 1);
        await session.AddGroupingInvoice(2, tenant_id: 8, agency: 2, no: 2);
        await session.AddGroupingInvoice(3, tenant_id: 8, agency: 2, no: 2);

        var projected = await session.InvoicesByContractAgency();
        var matched = await session.InvoicesOfAgency(new AgencyKey(2));

        await Assert
            .That(string.Join("|", projected.Select(x => $"{x.Agency.Id}:{x.N}")))
            .IsEqualTo("1:1|2:2");
        await Assert.That(string.Join("|", matched.Select(x => $"{x.No}:{x.N}"))).IsEqualTo("2:2");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Reference_inside_a_group_key_pairs_parts_written_in_another_order(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddGroupingChamber(1, year: 1, no: 2);
        await session.AddGroupingChamber(2, year: 2, no: 1);
        await session.AddGroupingBerth(new ChamberByYearAndNo(1, 2), n: 1);
        await session.AddGroupingBerth(new ChamberByYearAndNo(2, 1), n: 2);
        await session.AddGroupingStay(1, year: 1, no: 2, n: 1);
        await session.AddGroupingStay(2, year: 2, no: 1, n: 2);
        await session.AddGroupingStay(3, year: 2, no: 1, n: 2);

        var projected = await session.StaysByBerthChamber();
        var matched = await session.StaysInChamber(new ChamberByYearAndNo(1, 2));

        await Assert
            .That(string.Join("|", projected.Select(x => $"{x.Chamber.Year},{x.Chamber.No}:{x.N}")))
            .IsEqualTo("1,2:1|2,1:2");
        await Assert
            .That(string.Join("|", matched.Select(x => $"{x.N}:{x.Count}")))
            .IsEqualTo("1:1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Reference_inside_a_group_key_takes_the_part_that_it_shares_with_another_member(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // The same code in two tenants, and tenants and codes that swap: only the pair tells the offices apart.
        await session.AddGroupingOffice(1, tenant_id: 7, code: 8);
        await session.AddGroupingOffice(2, tenant_id: 8, code: 8);
        await session.AddGroupingOffice(3, tenant_id: 8, code: 7);
        await session.AddGroupingAssignment(tenant_id: 7, code: 8, no: 1);
        await session.AddGroupingAssignment(tenant_id: 8, code: 8, no: 2);
        await session.AddGroupingAssignment(tenant_id: 8, code: 7, no: 3);
        await session.AddGroupingTimesheet(1, new AssignmentKey(7, 8, 1));
        await session.AddGroupingTimesheet(2, new AssignmentKey(8, 8, 2));
        await session.AddGroupingTimesheet(3, new AssignmentKey(8, 8, 2));
        await session.AddGroupingTimesheet(4, new AssignmentKey(8, 7, 3));
        await session.AddGroupingTimesheet(5, null);

        var projected = await session.TimesheetsByAssignmentOffice();
        var ordered = await session.AssignedOffices();
        var matched = await session.TimesheetsOfOffice(new OfficeByTenantIdAndCode(8, 7));

        await Assert
            .That(
                string.Join(
                    "|",
                    projected
                        .Select(x =>
                            x.Office is { } office
                                ? $"{office.TenantId},{office.Code}:{x.N}"
                                : $"null:{x.N}"
                        )
                        .Order(StringComparer.Ordinal)
                )
            )
            .IsEqualTo("7,8:1|8,7:1|8,8:2|null:1");

        await Assert
            .That(
                string.Join(
                    "|",
                    ordered.Select(x => $"{x.Office!.Value.TenantId},{x.Office!.Value.Code}:{x.N}")
                )
            )
            .IsEqualTo("8,8:2|8,7:1|7,8:1");

        await Assert.That(string.Join("|", matched.Select(x => $"{x.No}:{x.N}"))).IsEqualTo("3:1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Reference_inside_a_group_key_takes_both_parts_that_one_member_stands_for(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // Vaults that differ in one part alone, and one whose wing is not its floor, which no locker can hold.
        await session.AddGroupingVault(1, wing: 1, floor: 1, no: 5);
        await session.AddGroupingVault(2, wing: 2, floor: 2, no: 5);
        await session.AddGroupingVault(3, wing: 2, floor: 2, no: 6);
        await session.AddGroupingVault(4, wing: 1, floor: 2, no: 5);
        await session.AddGroupingLocker(level: 1, no: 5, seq: 1);
        await session.AddGroupingLocker(level: 2, no: 5, seq: 2);
        await session.AddGroupingLocker(level: 2, no: 6, seq: 3);
        await session.AddGroupingVoucher(1, new LockerKey(1, 5, 1));
        await session.AddGroupingVoucher(2, new LockerKey(2, 5, 2));
        await session.AddGroupingVoucher(3, new LockerKey(2, 5, 2));
        await session.AddGroupingVoucher(4, new LockerKey(2, 6, 3));
        await session.AddGroupingVoucher(5, null);

        await session.AddGroupingCubby(u: 1, no: 5, pos: 1);
        await session.AddGroupingCubby(u: 2, no: 5, pos: 1);
        await session.AddGroupingSlip(1, new CubbyKey(1, 5, 1));
        await session.AddGroupingSlip(2, new CubbyKey(2, 5, 1));
        await session.AddGroupingSlip(3, new CubbyKey(2, 5, 1));

        var deeper = await session.SlipsByCubbyVault();
        var projected = await session.VouchersByLockerVault();
        var matched = await session.VouchersOfVault(new VaultByWingAndFloorAndNo(2, 2, 5));
        var unheld = await session.VouchersOfVault(new VaultByWingAndFloorAndNo(1, 2, 5));

        await Assert
            .That(
                string.Join(
                    "|",
                    projected
                        .Select(x =>
                            x.Vault is { } vault
                                ? $"{vault.Wing},{vault.Floor},{vault.No}:{x.N}"
                                : $"null:{x.N}"
                        )
                        .Order(StringComparer.Ordinal)
                )
            )
            .IsEqualTo("1,1,5:1|2,2,5:2|2,2,6:1|null:1");

        await Assert.That(string.Join("|", matched.Select(x => $"{x.Seq}:{x.N}"))).IsEqualTo("2:2");
        await Assert.That(unheld).IsEmpty();

        await Assert
            .That(
                string.Join(
                    "|",
                    deeper.Select(x =>
                        $"{x.Vault!.Value.Wing},{x.Vault!.Value.Floor},{x.Vault!.Value.No}:{x.N}"
                    )
                )
            )
            .IsEqualTo("1,1,5:1|2,2,5:2");
    }

    private static async Task SeedAsync(ISession session)
    {
        await session.AddGroupingShop(1, "north");
        await session.AddGroupingShop(2, "south");
        await session.AddGroupingShop(3, "west");

        await session.AddGroupingBuyer(10, "ada");
        await session.AddGroupingBuyer(20, "bob");
        await session.AddGroupingBuyer(30, "cyd");

        await session.AddGroupingCurrency("USD", 1.0m);
        await session.AddGroupingCurrency("EUR", 1.25m);

        await session.AddGroupingZone(1, 1.0m);
        await session.AddGroupingZone(2, 2.5m);

        var zone1 = new ZoneKey(1, 1.0m);
        var zone1Scaled = new ZoneKey(1, 1.00m);

        // Shop 1: 3 sales (2 paid by Ada & Bob, 1 draft by Ada); total = 1.0 + 1.00 + 80.0 = 82.0
        await session.AddGroupingSale(
            1,
            shop: 1,
            buyer: 10,
            currency: "USD",
            zone: zone1,
            status: "paid",
            total: 1.0m,
            quantity: 2,
            flag: true,
            tag: "vip",
            day: Day2,
            placed_at: MomentUtc
        );

        await session.AddGroupingSale(
            2,
            shop: 1,
            buyer: 20,
            currency: "EUR",
            zone: zone1Scaled,
            status: "paid",
            total: 1.00m,
            quantity: 3,
            flag: true,
            tag: null,
            day: Day2,
            placed_at: MomentSameUtc
        );

        await session.AddGroupingSale(
            3,
            shop: 1,
            buyer: 10,
            currency: "USD",
            zone: null,
            status: "draft",
            total: 80.0m,
            quantity: 1,
            flag: null,
            tag: "vip",
            day: Day3,
            placed_at: MomentLater
        );

        // Shop 2: 2 sales (both paid by Ada -> 1 distinct buyer); total = 25.0 + 25.0 = 50.0
        await session.AddGroupingSale(
            4,
            shop: 2,
            buyer: 10,
            currency: "EUR",
            zone: new ZoneKey(2, 2.5m),
            status: "paid",
            total: 25.0m,
            quantity: 2,
            flag: true,
            tag: "web",
            day: Day2,
            placed_at: MomentUtc
        );

        await session.AddGroupingSale(
            5,
            shop: 2,
            buyer: 10,
            currency: "USD",
            zone: null,
            status: "paid",
            total: 25.0m,
            quantity: 1,
            flag: false,
            tag: "web",
            day: Day3,
            placed_at: MomentLater
        );

        // Shop 3: 1 sale (paid by Cyd, older Day1); total = 100.0
        await session.AddGroupingSale(
            6,
            shop: 3,
            buyer: 30,
            currency: "USD",
            zone: null,
            status: "paid",
            total: 100.0m,
            quantity: 1,
            flag: true,
            tag: null,
            day: Day1,
            placed_at: MomentLater
        );

        // Deliveries: sale 1 has two deliveries (dhl, ups), sale 2 has one with null carrier, sale 4 has dhl;
        // sales 3, 5, 6 have no delivery.
        await session.AddGroupingDelivery(101, sale: 1, carrier: "dhl");
        await session.AddGroupingDelivery(102, sale: 1, carrier: "ups");
        await session.AddGroupingDelivery(103, sale: 2, carrier: null);
        await session.AddGroupingDelivery(104, sale: 4, carrier: "dhl");
    }
}
