using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Store;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A filter with <c>when</c> in every query in parentheses (102): each combination of what is given has the rows that the
/// same filters have over the same rows in memory.
/// </summary>
public sealed class NestedWhenConformanceTests
{
    private static readonly DateOnly?[] Days =
    [
        null,
        new DateOnly(2026, 1, 10),
        new DateOnly(2026, 3, 1),
        new DateOnly(2027, 1, 1),
    ];

    private static readonly string?[] Codes = [null, "A", "Z", "none"];

    private static readonly int?[] Numbers = [null, 0, 1, 2, 4];

    private static readonly Row[] Orders =
    [
        new(1, 1, 10.10m, 1, new DateOnly(2026, 1, 1), "A"),
        new(2, 1, 20.20m, 2, new DateOnly(2026, 2, 1), "B"),
        new(3, 1, 0.30m, 3, new DateOnly(2026, 3, 1), "A"),
        new(4, 2, 100m, 4, new DateOnly(2026, 1, 15), "Z"),
        new(5, 1, 0.10m, 5, new DateOnly(2026, 4, 1), null),
    ];

    private static readonly (int Id, string Name)[] Customers =
    [
        (1, "ada"),
        (2, "bob"),
        (3, "cyd"),
    ];

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_filter_that_is_off_leaves_the_condition_around_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        foreach (var since in Days)
        {
            foreach (var coded in Codes)
            {
                await Expect(
                    await session.FilteredAny(since, coded).ToListAsync(),
                    c => Of(c).Any(x => From(x, since) && Coded(x, coded))
                );
            }

            await Expect(
                await session.FilteredNone(since).ToListAsync(),
                c => !Of(c).Any(x => From(x, since))
            );

            await Expect(
                await session.FilteredAll(2, since).ToListAsync(),
                c => Of(c).Where(x => From(x, since)).All(x => x.Quantity >= 2)
            );

            foreach (var least in Numbers)
            {
                await Expect(
                    await session.FilteredInsideFiltered(least, since).ToListAsync(),
                    c => least is null || (c >= least && Of(c).Any(x => From(x, since)))
                );
            }
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_parameters_around_keep_their_values(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        foreach (var since in Days)
        {
            foreach (var coded in Codes)
            {
                var read = await session.FilteredAmongOthers(1, 5, 2, since, coded).ToListAsync();

                var expected = Customers
                    .Select(x => x.Id)
                    .Where(c =>
                        Of(c)
                            .Any(x =>
                                x.Quantity < 5 && From(x, since) && Coded(x, coded) && x.Id != 1
                            )
                    )
                    .OrderByDescending(c => Of(c).Count(x => Coded(x, coded) && x.Quantity >= 1))
                    .ThenBy(x => x)
                    .Take(2)
                    .Select(c => $"{c} {Of(c).Count(x => x.Quantity >= 1 && From(x, since))} 2");

                await Assert
                    .That(Text(read.Select(x => $"{x.Id} {x.Above} {x.Size}")))
                    .IsEqualTo(Text(expected));

                var joined = await session.FilteredJoin(since, coded).ToListAsync();

                await Assert
                    .That(Text(joined.Select(x => $"{x.Id}")))
                    .IsEqualTo(
                        Text(
                            Orders
                                .Where(x => From(x, since) && Coded(x, coded))
                                .Select(x => $"{x.Id}")
                        )
                    );
            }
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Collections_and_aggregates_are_filtered_by_what_is_given(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        foreach (var since in Days)
        {
            foreach (var least in Numbers)
            {
                foreach (var skipped in new int?[] { null, 1 })
                {
                    foreach (var size in new int?[] { null, 2 })
                    {
                        var read = await session
                            .FilteredCollections(since, least, skipped, size)
                            .ToListAsync();

                        await Assert
                            .That(
                                Text(
                                    read.Select(x =>
                                        string.Create(
                                            CultureInfo.InvariantCulture,
                                            $"{x.Id} {x.N} {x.Twice} [{string.Join(",", x.Ids)}] {x.Total:0.00} {x.Largest} {x.Mean:0.00}"
                                        )
                                    )
                                )
                            )
                            .IsEqualTo(Text(Collected(since, least, skipped, size)));
                    }
                }
            }
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_page_inside_and_queries_three_deep_are_left_out_one_by_one(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        foreach (var least in Numbers)
        {
            foreach (var size in Numbers)
            {
                await Expect(
                    await session.FilteredPageInside(size, least).ToListAsync(),
                    c => least is null || Of(c).Take(size ?? int.MaxValue).Count() >= least
                );
            }

            foreach (var coded in Codes)
            {
                foreach (var name in new[] { null, "ada", "bob" })
                {
                    var expected = Customers.Count(c =>
                        (name is null || c.Name == name)
                        && Of(c.Id)
                            .Any(x => Coded(x, coded) && (least is null || x.Quantity >= least))
                    );

                    await Assert
                        .That(await session.FilteredThreeDeep(name, coded, least))
                        .IsEqualTo(expected);
                }
            }
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_aggregate_over_a_group_whose_filters_are_off_reads_every_row(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        foreach (var least in Numbers)
        {
            foreach (var most in Numbers)
            {
                var read = await session.FilteredGroups(least, most).ToListAsync();

                var written = read.Select(x =>
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{x.Code} {x.All} {x.N} {x.Total:0.00} {x.Largest} {x.Weights} {x.Light}"
                    )
                );

                await Assert.That(Sorted(written)).IsEqualTo(Sorted(Grouped(least, most)));
            }

            var paged = await session.FilteredGroupsOfAPage(1, least).ToListAsync();

            var afterTheFirst = Orders
                .Where(x => x.Code is not null)
                .GroupBy(x => x.Code)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Skip(1)
                .Select(g => $"{g.Key} {g.Count(x => Least(x, least))}");

            await Assert
                .That(Text(paged.Select(x => $"{x.Code} {x.N}")))
                .IsEqualTo(Text(afterTheFirst));

            foreach (var over in new decimal?[] { null, 0.2m, 10.2m, 50m })
            {
                var read = await session.FilteredGroupsOfTotals(least, over).ToListAsync();

                var expected = Orders
                    .GroupBy(x => x.Code)
                    .Where(g =>
                        over is null
                        || g.Where(x => least is null || x.Quantity >= least).Sum(x => x.Total)
                            >= over
                    )
                    .Select(g => $"{g.Key} {g.Count()}");

                await Assert
                    .That(Sorted(read.Select(x => $"{x.Code} {x.N}")))
                    .IsEqualTo(Sorted(expected));
            }
        }
    }

    private static IEnumerable<string> Grouped(int? least, int? most) =>
        Orders
            .GroupBy(x => x.Code)
            .Where(g => g.Any(x => Least(x, least) && Most(x, most)))
            .Select(g =>
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{g.Key} {g.Count()} {g.Count(x => Least(x, least))} {g.Where(x => Least(x, least) && Most(x, most)).Sum(x => x.Total):0.00} {g.Where(x => Most(x, most)).Max(x => (int?)x.Quantity)} {(g.Any(x => Least(x, least)) ? 1 : 0)} {g.Where(x => Least(x, least)).All(x => x.Quantity < 5)}"
                )
            );

    private static IEnumerable<string> Collected(
        DateOnly? since,
        int? least,
        int? skipped,
        int? size
    )
    {
        foreach (var (id, _) in Customers)
        {
            var recent = Of(id).Where(x => From(x, since)).ToList();

            if (least is not null && recent.Count < least)
            {
                continue;
            }

            var ids = recent.Skip(skipped ?? 0).Take(size ?? int.MaxValue).Select(x => x.Id);
            var mean = Of(id).Where(x => Least(x, least)).Average(x => (double?)x.Quantity);

            yield return string.Create(
                CultureInfo.InvariantCulture,
                $"{id} {recent.Count} {recent.Count * 2} [{string.Join(",", ids)}] {recent.Sum(x => x.Total):0.00} {recent.Max(x => (int?)x.Quantity)} {mean:0.00}"
            );
        }
    }

    private static async Task Expect(IReadOnlyList<Customer> read, Func<int, bool> isExpected)
    {
        var expected = Customers.Select(x => x.Id).Where(isExpected);

        await Assert
            .That(string.Join(",", read.Select(x => x.Id)))
            .IsEqualTo(string.Join(",", expected));
    }

    private static async Task<ISession> SeededAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        return session;
    }

    private static IEnumerable<Row> Of(int customer) => Orders.Where(x => x.Customer == customer);

    private static bool From(Row order, DateOnly? since) => since is null || order.Day >= since;

    private static bool Coded(Row order, string? code) => code is null || order.Code == code;

    private static bool Least(Row order, int? least) => least is null || order.Quantity >= least;

    private static bool Most(Row order, int? most) => most is null || order.Quantity <= most;

    private static string Text(IEnumerable<string> rows) => string.Join("|", rows);

    private static string Sorted(IEnumerable<string> rows) =>
        Text(rows.Order(StringComparer.Ordinal));

    private sealed record Row(
        int Id,
        int Customer,
        decimal Total,
        int Quantity,
        DateOnly Day,
        string? Code
    );
}
