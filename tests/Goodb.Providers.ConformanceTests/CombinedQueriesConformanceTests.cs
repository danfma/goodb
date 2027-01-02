using System.Text;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Combined;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 098: one list from several queries, on PostgreSQL and SQLite.</summary>
public sealed class CombinedQueriesConformanceTests
{
    private static readonly Guid Reference = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static readonly DateTime Moment = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_page_is_of_the_rows_of_both_queries(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.CombinedStatement(holder: 1, size: 3);
        var named = await session.CombinedNamed(holder: 1, size: 3);

        // As numbers: as texts, 9.5 would be more than 100. A missing amount is the least.
        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x =>
                        FormattableString.Invariant(
                            $"{x.Kind} {x.Day:yyyy-MM-dd} {x.Amount:0.##} {x.Reason}"
                        )
                    )
                )
            )
            .IsEqualTo(
                "payment 2026-01-02 100 |refund 2026-01-03 20.25 broken|payment 2026-01-01 9.5 "
            );

        await Assert
            .That(named.Select(x => (x.Kind, x.Day, x.Amount, x.Reason)))
            .IsEquivalentTo(rows.Select(x => (x.Kind, x.Day, x.Amount, x.Reason)));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_write_is_filtered_by_the_rows_of_both_queries(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(await session.MarkCombinedPayments(100m)).IsEqualTo(0);
        await Assert.That(await session.MarkCombinedPayments(20m)).IsEqualTo(2);
        await Assert.That(await session.DeleteCombinedPayments(20m)).IsEqualTo(1);
        var left = await session.CombinedPaymentsLeft();

        await Assert
            .That(string.Join(", ", left.Select(x => $"{x.Id} {x.Units}")))
            .IsEqualTo("1 77, 2 77");

        await session.DeleteCombinedPayments(100m);
        await Assert.That(await session.CombinedPaymentsLeft()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Equal_rows_stay_and_distinct_removes_them(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var repeated = await session.CombinedRepeated();
        var distinct = await session.CombinedDistinct();
        var inside = await session.CombinedDistinctInside();

        await Assert
            .That(
                repeated.Select(x => x.Amount).SequenceEqual([1.5m, 1.5m, 9.5m, 9.5m, 100m, 100m])
            )
            .IsTrue();

        await Assert
            .That(inside.Select(x => x.Amount).SequenceEqual(repeated.Select(x => x.Amount)))
            .IsTrue();

        await Assert
            .That(distinct.Select(x => x.Amount).SequenceEqual([1.5m, 9.5m, 100m]))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_page_inside_the_parentheses_is_of_that_query(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.CombinedFirstOfEach();
        var distinct = await session.CombinedDistinctPage();

        await Assert
            .That(
                rows.Select(x => (x.Kind, x.Id, x.Amount))
                    .SequenceEqual([("payment", 2, 100m), ("refund", 11, 20.25m)])
            )
            .IsTrue();

        await Assert
            .That(distinct.Select(x => x.Units).SequenceEqual([2L, 3L, 5L, 6_000_000_000L]))
            .IsTrue();

        await Assert.That(distinct[3].Twice).IsEqualTo(12_000_000_000L);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Every_kind_of_value_may_be_missing_in_one_query(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var last = await session.CombinedMissingLast();
        var first = await session.CombinedMissingFirst();

        await Assert.That(last.Select(x => x.Id).SequenceEqual([1, 2, 3, 11, 12])).IsTrue();
        await Assert.That(first.Select(x => x.Id).SequenceEqual([1, 2, 3, 11, 12])).IsTrue();

        var row = first[0];

        await Assert.That(row.Day).IsEqualTo(new DateOnly(2026, 1, 1));
        await Assert.That(row.Amount).IsEqualTo(9.5m);
        await Assert.That(row.Units).IsEqualTo(1);
        await Assert.That(row.Flag!.Value).IsTrue();
        await Assert.That(row.Ref).IsEqualTo(Reference);
        await Assert.That(row.At).IsEqualTo(Moment);

        await Assert
            .That(row.Local)
            .IsEqualTo(DateTime.SpecifyKind(Moment, DateTimeKind.Unspecified));

        await Assert.That(row.Hour).IsEqualTo(new TimeOnly(8, 30));
        await Assert.That(row.Ratio).IsEqualTo(1.5d);
        await Assert.That(row.Weight).IsEqualTo(2.5f);
        await Assert.That(row.Letter).IsEqualTo('x');
        await Assert.That(row.Data).Contains("\"k\"");
        await Assert.That(row.Bytes!.SequenceEqual(new byte[] { 0, 255 })).IsTrue();
        await Assert.That(row.Mail).IsEqualTo("a@b.c");
        await Assert.That(row.Tags!.SequenceEqual(["t", "u"])).IsTrue();
        await Assert.That(row.Code).IsEqualTo("P1");

        foreach (var missing in new[] { last[3], last[4] })
        {
            await Assert.That(missing.Day).IsNull();
            await Assert.That(missing.Amount).IsNull();
            await Assert.That(missing.Units).IsNull();
            await Assert.That(missing.Flag).IsNull();
            await Assert.That(missing.Ref).IsNull();
            await Assert.That(missing.At).IsNull();
            await Assert.That(missing.Local).IsNull();
            await Assert.That(missing.Hour).IsNull();
            await Assert.That(missing.Ratio).IsNull();
            await Assert.That(missing.Weight).IsNull();
            await Assert.That(missing.Letter).IsNull();
            await Assert.That(missing.Data).IsNull();
            await Assert.That(missing.Bytes).IsNull();
            await Assert.That(missing.Mail).IsNull();
            await Assert.That(missing.Tags).IsNull();
            await Assert.That(missing.Code).IsNull();
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Numbers_of_several_types_are_compared_and_ordered_as_the_widest(
        string provider
    )
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.CombinedNumbers();

        await Assert
            .That(rows.Select(x => x.Value).SequenceEqual([7m, 7m, 9.5m, 100m, 6_000_000_000m]))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_when_holds_inside_each_query_and_around_them(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var all = await session.CombinedFilters(day: default, kind: default);
        var late = await session.CombinedFilters(day: new DateOnly(2026, 1, 2), kind: default);

        var lateRefunds = await session.CombinedFilters(
            day: new DateOnly(2026, 1, 2),
            kind: "refund"
        );

        var named = await session.CombinedNamedFilter(day: default);
        var namedLate = await session.CombinedNamedFilter(day: new DateOnly(2026, 1, 3));

        await Assert
            .That(named.Select(x => (x.Id, x.Twice)).SequenceEqual([(1, 4), (2, 2)]))
            .IsTrue();

        await Assert.That(namedLate.Select(x => (x.Id, x.Twice)).SequenceEqual([(2, 2)])).IsTrue();
        await Assert.That(all.Select(x => x.Id).SequenceEqual([1, 2, 3, 11, 12])).IsTrue();
        await Assert.That(late.Select(x => x.Id).SequenceEqual([2, 3, 11])).IsTrue();
        await Assert.That(lateRefunds.Select(x => x.Id).SequenceEqual([11])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_rows_are_grouped_joined_and_filtered_after_a_page(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var kinds = await session.CombinedByKind();
        var holders = await session.CombinedWithHolders();
        var after = await session.CombinedAfterPage();
        var single = await session.CombinedSingle();

        await Assert
            .That(
                kinds
                    .Select(x => (x.Kind, x.Rows, x.Total))
                    .SequenceEqual([("payment", 3, 111m), ("refund", 2, 20.25m)])
            )
            .IsTrue();

        await Assert
            .That(
                holders
                    .Select(x => (x.Name, x.Amount, x.Twice))
                    .SequenceEqual([("ada", 20.25m, 40.5m), ("ada", 100m, 200m)])
            )
            .IsTrue();

        await Assert.That(after.Select(x => x.Id).SequenceEqual([3, 1, 2])).IsTrue();

        await Assert
            .That(single.Select(x => (x.Id, x.Total)).SequenceEqual([(1, 109.5m)]))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Aggregates_and_lists_read_them_inside_another_query(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var totals = await session.CombinedTotals();
        var holders = await session.CombinedOfHolders();
        var nested = await session.CombinedNested();

        await Assert.That(totals.Rows).IsEqualTo(5);
        await Assert.That(totals.Total).IsEqualTo(131.25m);
        await Assert.That(totals.Dear).IsFalse();
        await Assert.That(holders.Select(x => x.Moves).SequenceEqual([3, 1])).IsTrue();

        await Assert
            .That(
                holders[0]
                    .List.Select(x => (x.Id, x.Amount))
                    .SequenceEqual([(1, 9.5m), (2, 100m), (11, 20.25m), (12, null)])
            )
            .IsTrue();

        await Assert.That(holders[1].List.Select(x => x.Id).SequenceEqual([3])).IsTrue();
        await Assert.That(nested.Select(x => x.Id).SequenceEqual([1, 2, 2, 3, 11, 12])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_stream_reads_them_into_a_type_of_the_user(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var written = new StringBuilder();

        await foreach (var move in session.CombinedStreamed())
        {
            written.Append(FormattableString.Invariant($"{move.Id}:{move.Amount:0.##} "));
        }

        await Assert.That(written.ToString()).IsEqualTo("1:9.5 2:100 3:1.5 11:20.25 12: ");
    }

    // Feature 094 inside one query, and over the rows of all of them.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_first_of_each_key_are_picked_in_a_query_and_in_the_list(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var inside = await session.CombinedPickedInside();
        var around = await session.CombinedPicked();

        await Assert.That(inside.Select(x => x.Id).SequenceEqual([2, 3, 11, 12])).IsTrue();
        await Assert.That(around.Select(x => x.Id).SequenceEqual([2, 11, 3])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_column_of_a_join_keeps_its_name_in_a_query_that_is_sealed(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var first = await session.CombinedJoinedPickFirst();
        var second = await session.CombinedJoinedPickSecond();
        var page = await session.CombinedJoinedAfterPage();

        await Assert
            .That(
                first
                    .Select(x => (x.Id, x.Name))
                    .SequenceEqual([(2, "ada"), (3, "bo"), (11, "R1"), (12, "R2")])
            )
            .IsTrue();

        await Assert
            .That(
                second
                    .Select(x => (x.Id, x.Name))
                    .SequenceEqual([(2, "ada"), (3, "bo"), (11, "R1"), (12, "R2")])
            )
            .IsTrue();

        await Assert
            .That(
                page.Select(x => (x.Id, x.Name)).SequenceEqual([(2, "ada"), (11, "R1"), (12, "R2")])
            )
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_aggregate_reads_a_name_of_the_rows_of_several_queries(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var row = await session.CombinedNamedRows();

        await Assert.That(row.Later).IsEqualTo(3);
        await Assert.That(row.Total).IsEqualTo(131.25m);
        await Assert.That(row.OfPage).IsEqualTo(1);
    }

    // SQLite orders every number before every text, and a Decimal is a text there.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_count_of_groups_beside_a_decimal_is_ordered_as_one(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.CombinedCountsAndAmounts();
        var single = await session.CombinedSingleCountsAndAmounts();
        var largest = await session.CombinedLargestAndAmounts();

        await Assert
            .That(rows.Select(x => x.Value).SequenceEqual([1m, 1.5m, 2m, 9.5m, 100m]))
            .IsTrue();

        await Assert
            .That(single.Select(x => x.Value).SequenceEqual([1m, 1.5m, 9.5m, 100m]))
            .IsTrue();

        await Assert
            .That(largest.Select(x => x.Value).SequenceEqual([1.5m, 2m, 9.5m, 100m]))
            .IsTrue();
    }

    [Test]
    public async Task The_policy_of_each_table_holds_inside_each_query()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await school.SeedAsync();
        var ofNorth = await NamesAsync(school, IsolatedSchool.North);
        var ofSouth = await NamesAsync(school, IsolatedSchool.South);
        await using var north = await school.OpenAsync(IsolatedSchool.North);
        var ofSession = await north.IsolatedNamesOfSession();
        var listed = await north.IsolatedNamesListed();

        await Assert.That(ofNorth.Select(x => x.Kind).Distinct().Count()).IsEqualTo(2);
        await Assert.That(ofNorth.All(x => x.Id < 100)).IsTrue();
        await Assert.That(ofSouth.All(x => x.Id > 100)).IsTrue();
        await Assert.That(ofSouth.Select(x => x.Kind).Distinct().Count()).IsEqualTo(2);
        await Assert.That(ofSession.Count).IsEqualTo(ofNorth.Count);
        await Assert.That(ofSession.All(x => x.Tenant == IsolatedSchool.North)).IsTrue();

        await Assert
            .That(listed.Select(x => (x.Id, x.Kind)))
            .IsEquivalentTo(ofNorth.Select(x => (x.Id, x.Kind)));

        await Assert.That(listed.All(x => x.Tenant == IsolatedSchool.North)).IsTrue();
    }

    // As texts, 10 and 100 would be less than 9.25, and as numbers 9 would come before them among the codes.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_cast_in_one_query_meets_the_member_of_the_other(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddCombinedHolder(1, "ada");
        await AddPaymentAsync(session, 1, holder: 1, day: 1, 1m, units: 9);
        await AddPaymentAsync(session, 2, holder: 1, day: 1, 1m, units: 10);
        await AddPaymentAsync(session, 3, holder: 1, day: 1, 1m, units: 100);
        await session.AddCombinedRefund(11, 1, null, 9.5m, 1, null, "2");
        await session.AddCombinedRefund(12, 1, null, 20.25m, 1, null, "R1");
        await session.AddCombinedRefund(13, 1, null, null, 1, null, "3");
        await session.AddCombinedRefund(14, 1, null, 1.5m, 1, null, "11");

        var amounts = await session.CombinedCastAmounts(least: 9.25m);
        var codes = await session.CombinedCastCodes(after: "10");

        await Assert
            .That(
                amounts
                    .Select(x => (x.Id, x.Code, x.Amount))
                    .SequenceEqual([
                        (11, "2", 9.5m),
                        (2, "10", 10m),
                        (12, "R1", 20.25m),
                        (3, "100", 100m),
                    ])
            )
            .IsTrue();

        await Assert
            .That(
                codes
                    .Select(x => (x.Id, x.Code, x.Amount))
                    .SequenceEqual([
                        (3, "100", 100m),
                        (14, "11", 1.5m),
                        (11, "2", 9.5m),
                        (13, "3", null),
                        (1, "9", 9m),
                        (12, "R1", 20.25m),
                    ])
            )
            .IsTrue();
    }

    // Sao Paulo is three hours behind UTC. One value is equal to the bound, and others are a microsecond from it.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_time_of_a_zone_in_one_query_meets_a_stored_one(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var bound = new DateTime(2026, 3, 3, 23, 0, 0, DateTimeKind.Unspecified);

        await session.AddCombinedHolder(1, "ada");

        await AddPaymentAtAsync(
            session,
            1,
            at: new DateTime(2026, 3, 4, 2, 0, 0, DateTimeKind.Utc),
            local: bound.AddMicroseconds(1)
        );

        await AddPaymentAtAsync(
            session,
            2,
            at: new DateTime(2026, 3, 4, 5, 0, 0, DateTimeKind.Utc),
            local: bound.AddMicroseconds(-1)
        );

        var rows = await session.CombinedZone(since: bound);

        await Assert
            .That(
                rows.Select(x => (x.Id, x.Side, x.Local))
                    .SequenceEqual([
                        (1, "zone", bound),
                        (1, "stored", bound.AddMicroseconds(1)),
                        (2, "zone", bound.AddHours(3)),
                    ])
            )
            .IsTrue();
    }

    // The pool has one connection, so the session of one tenant ends before that of the other begins.
    private static async Task<IReadOnlyList<IsolatedNamesResult>> NamesAsync(
        IsolatedSchool school,
        Guid tenant
    )
    {
        await using var session = await school.OpenAsync(tenant);

        return await session.IsolatedNames();
    }

    // Each query takes the rows that are passed over and those of the page. With one place for each row the page is the
    // same; with ties it has the same days, and of the rows of one day it may have others.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_page_of_the_first_rows_of_each_query_is_that_of_all(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        // Few days for many rows, in both, each written in an order that is not that of its key.
        for (var i = 0; i < 40; i++)
        {
            var id = 100 + (i * 7 % 40);
            await AddPaymentAsync(session, id, holder: 1, day: 1 + (i % 3), 1m, units: 1);
            var day = i % 4 == 3 ? (DateOnly?)null : new DateOnly(2026, 1, 1 + (i % 4));
            await session.AddCombinedRefund(id, 1, day, 1m, 1, null, "R");
        }

        foreach (var size in new[] { 1, 7, 20 })
        {
            for (var passed = 0; passed <= 90; passed += 5)
            {
                var all = await session.CombinedPage(passed, size);
                var first = await session.CombinedPageOfFirst(passed + size, passed, size);
                var tied = await session.CombinedTiedPage(passed, size);
                var tiedFirst = await session.CombinedTiedPageOfFirst(passed + size, passed, size);
                var page = $"skip {passed} take {size}";

                await Assert
                    .That(string.Join(", ", first.Select(x => $"{x.Kind} {x.Id} {x.Day}")))
                    .IsEqualTo(string.Join(", ", all.Select(x => $"{x.Kind} {x.Id} {x.Day}")))
                    .Because(page);

                await Assert
                    .That(string.Join(", ", tiedFirst.Select(x => $"{x.Day}")))
                    .IsEqualTo(string.Join(", ", tied.Select(x => $"{x.Day}")))
                    .Because(page);
            }
        }
    }

    // Feature 128. An 'order by' or a 'take' of the whole list would give other rows: the payments are the two of the
    // greatest amounts, and the refund the last one, whose amount is null.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_query_of_a_list_has_its_own_clauses(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.ListedFirstOfEach(2);
        var streamed = new List<string>();

        await foreach (var row in session.ListedStream(1))
        {
            streamed.Add($"{row.Id} {row.Reason}");
        }

        await Assert
            .That(rows.Select(x => (x.Id, x.Day, x.Amount, x.Code)))
            .IsEquivalentTo(
                new (int, DateOnly?, decimal?, string)[]
                {
                    (2, new DateOnly(2026, 1, 2), 100m, "P2"),
                    (1, new DateOnly(2026, 1, 1), 9.5m, "P1"),
                    (12, null, null, "R2"),
                }
            );

        await Assert.That(streamed).IsEquivalentTo(["1 ", "2 ", "11 broken", "12 "]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_is_read_by_a_let_by_an_aggregate_and_as_a_member(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.ListedPlaces();

        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x =>
                        $"{x.Id} {x.Moves} {string.Join(",", x.List.Select(y => y.Id).Order())} {x.First}"
                    )
                )
            )
            .IsEqualTo("1 4 2,11,12 2|2 1 3 2");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_view_is_a_list_of_queries(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.ListedView();

        await Assert
            .That(rows.Select(x => (x.Id, x.Amount, x.Kind, x.Code)))
            .IsEquivalentTo(
                new (int, decimal?, string, string)[]
                {
                    (2, 100m, "payment", "P2"),
                    (3, 1.5m, "payment", "P3"),
                    (11, 20.25m, "refund", "R1"),
                    (12, null, "refund", "R2"),
                }
            );
    }

    // Ada has two payments and two refunds, one of no amount and no day; Bo has one payment.
    private static async Task<ProviderHarness> SeededAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddCombinedHolder(1, "ada");
        await session.AddCombinedHolder(2, "bo");
        await AddPaymentAsync(session, 1, holder: 1, day: 1, 9.5m, units: 1);
        await AddPaymentAsync(session, 2, holder: 1, day: 2, 100m, units: 2);
        await AddPaymentAsync(session, 3, holder: 2, day: 5, 1.5m, units: 3);

        await session.AddCombinedRefund(
            11,
            1,
            new DateOnly(2026, 1, 3),
            20.25m,
            6_000_000_000,
            "broken",
            "R1"
        );

        await session.AddCombinedRefund(12, 1, null, null, 5, null, "R2");

        return harness;
    }

    private static async Task AddPaymentAtAsync(
        ISession session,
        int id,
        DateTime at,
        DateTime local
    ) =>
        await session.AddCombinedPayment(
            id,
            holder: 1,
            new DateOnly(2026, 1, 1),
            1m,
            units: 1,
            Reference,
            at,
            local,
            new TimeOnly(8, 30),
            "{}",
            [],
            [],
            "P"
        );

    private static async Task AddPaymentAsync(
        ISession session,
        int id,
        int holder,
        int day,
        decimal amount,
        int units
    ) =>
        await session.AddCombinedPayment(
            id,
            holder,
            new DateOnly(2026, 1, day),
            amount,
            units,
            Reference,
            Moment,
            DateTime.SpecifyKind(Moment, DateTimeKind.Unspecified),
            new TimeOnly(8, 30),
            """{"k": 1}""",
            [0, 255],
            ["t", "u"],
            "P" + id.ToString(System.Globalization.CultureInfo.InvariantCulture)
        );
}
