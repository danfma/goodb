using System.Data.Common;
using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Till;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 093: a filter by the day of an instant in a time zone also bounds the instant itself, which its index serves,
/// and no row comes or goes for it.
/// </summary>
public sealed class InstantRangeConformanceTests
{
    private const string Havana = "America/Havana";

    // A payment every five minutes for some months, all of one tenant.
    private const string ManyPayments = """
        INSERT INTO "till"."payment" ("id", "tenant", "paid_at")
        SELECT n, 1, TIMESTAMPTZ '2025-10-01 00:00:00Z' + n * INTERVAL '5 minutes' FROM generate_series(1, 50000) n;
        ANALYZE "till"."payment";

        """;

    private static readonly DateOnly Day = new(2025, 11, 2);

    private static readonly string[] Zones =
    [
        "UTC",
        Havana,
        "America/Sao_Paulo",
        "Pacific/Kiritimati",
        "Pacific/Pago_Pago",
    ];

    // Around the night when the clocks of Havana go back over midnight, and the ends of the calendar.
    private static readonly DateOnly[] Days =
    [
        Day.AddDays(-1),
        Day,
        Day.AddDays(1),
        DateOnly.MinValue,
        DateOnly.MinValue.AddDays(1),
        DateOnly.MaxValue.AddDays(-2),
        DateOnly.MaxValue.AddDays(-1),
        DateOnly.MaxValue,
    ];

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_filter_keeps_the_rows_that_its_comparison_is_true_of(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);
        var differences = new List<string>();
        var kept = 0;

        foreach (var zone in Zones)
        {
            foreach (var day in Days)
            {
                var judged = await session.Judged(zone, day);

                void Compare(string filter, IEnumerable<int> found, Func<JudgedResult, int> judge)
                {
                    var rows = string.Join(' ', found);
                    var expected = judged.Where(x => judge(x) == 1).Select(x => x.Id).ToList();
                    kept += expected.Count;

                    if (rows != string.Join(' ', expected))
                    {
                        differences.Add($"{filter} {day:O} in {zone}: {rows}");
                    }
                }

                Compare("on", (await session.PaidOn(zone, day)).Select(x => x.Id), x => x.On);

                Compare(
                    "before",
                    (await session.PaidBefore(zone, day)).Select(x => x.Id),
                    x => x.Before
                );

                Compare(
                    "until",
                    (await session.PaidUntil(zone, day)).Select(x => x.Id),
                    x => x.Until
                );

                Compare(
                    "after",
                    (await session.PaidAfter(zone, day)).Select(x => x.Id),
                    x => x.After
                );

                Compare(
                    "since",
                    (await session.PaidSince(zone, day)).Select(x => x.Id),
                    x => x.Since
                );

                Compare(
                    "day of",
                    (await session.DayOfPaid(zone, day)).Select(x => x.Id),
                    x => x.On
                );

                Compare(
                    "day after",
                    (await session.DayAfterPaid(zone, day)).Select(x => x.Id),
                    x => x.Before
                );

                Compare(
                    "day before",
                    (await session.DayBeforePaid(zone, day)).Select(x => x.Id),
                    x => x.After
                );

                Compare(
                    "not on",
                    (await session.NotPaidOn(zone, day)).Select(x => x.Id),
                    x => x.NotOn
                );

                Compare("own zone", (await session.PaidOnThere(day)).Select(x => x.Id), x => x.Own);
            }
        }

        await Assert.That(string.Join('\n', differences)).IsEqualTo(string.Empty);
        await Assert.That(kept).IsGreaterThan(10_000);
    }

    // The day has 25 hours, the last two of which are apart from the rest in UTC by nothing: 04:00 to 05:00 is read twice.
    [Test]
    public async Task A_day_whose_midnight_comes_twice_has_all_of_its_hours() =>
        await AssertSameOnBoth(
            async session => [$"{(await session.PaidOn(Havana, Day)).Count}"],
            "50"
        );

    [Test]
    public async Task The_first_and_the_last_day_have_the_first_and_the_last_instant() =>
        await AssertSameOnBoth(
            async session =>
                [
                    Ids((await session.PaidOn("UTC", DateOnly.MinValue)).Select(x => x.Id)),
                    Ids((await session.PaidUntil("UTC", DateOnly.MinValue)).Select(x => x.Id)),
                    Ids((await session.PaidOn("UTC", DateOnly.MaxValue)).Select(x => x.Id)),
                    Ids((await session.PaidSince("UTC", DateOnly.MaxValue)).Select(x => x.Id)),
                ],
            "1001",
            "1001",
            "1002",
            "1002"
        );

    [Test]
    public async Task A_time_that_is_computed_once_is_filtered_by_its_day() =>
        await AssertSameOnBoth(
            async session =>
                [
                    Text((await session.DaysOfTenant(1, Havana, Day)).Select(x => x.Id)),
                    Text((await session.OfTenantOn(1, Havana, Day)).Select(x => x.Id)),
                    Text((await session.PaidBetween(Havana, Day, Day)).Select(x => x.Id)),
                    Text((await session.PaidBetween(Havana, Day, null)).Select(x => x.Id)),
                    Text((await session.PaidBetween(Havana, null, Day)).Select(x => x.Id)),
                    Text((await session.PaidBetween(Havana, null, null)).Select(x => x.Id)),
                ],
            "50 from 57 to 106",
            "50 from 57 to 106",
            "50 from 57 to 106",
            "89 from 57 to 1002",
            "107 from 1 to 1001",
            "147 from 1 to 1003"
        );

    [Test]
    public async Task A_statement_with_a_when_beside_the_day_keeps_its_rows() =>
        await AssertSameOnBoth(
            async session =>
                [
                    $"{(await session.PaidOnOf(Havana, Day, null)).Count}",
                    $"{(await session.PaidOnOf(Havana, Day, 1)).Count}",
                    $"{(await session.PaidOnOf(Havana, Day, 2)).Count}",
                ],
            "50",
            "50",
            "0"
        );

    [Test]
    public async Task The_day_is_that_of_the_row_around_the_query() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddClosing(1, 1, Day);
                await session.AddClosing(2, 1, null);
                await session.AddClosing(3, 2, Day);
                await session.AddClosing(4, 1, DateOnly.MaxValue);

                return
                [
                    .. (await session.PaymentsOfClosings("UTC")).Select(x =>
                        $"{x.Id} {x.Paid} {x.Since}"
                    ),
                ];
            },
            "1 48 97",
            "2 0 0",
            "3 0 0",
            "4 1 1"
        );

    [Test]
    public async Task A_mutation_writes_the_rows_of_the_day() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddReceipt(1, 57, null);
                await session.AddReceipt(2, 56, null);
                await session.AddReceipt(3, null, null);
                var due = new DateOnly(2000, 1, 1);
                var found = Ids((await session.ReceiptsOn(Havana, Day)).Select(x => x.Id));

                await session.MoveDay(Havana, Day, due);
                var moved = Text((await session.DueOn(due)).Select(x => x.Id));

                await session.DropReceipts(Havana, Day);
                var receipts = Ids((await session.AllReceipts()).Select(x => x.Id));

                await session.DropDay(1, Havana, Day);
                var left = (await session.AllPayments()).Count;

                return [found, moved, receipts, $"{left}"];
            },
            "1",
            "50 from 57 to 106",
            "2 3",
            "97"
        );

    // Payment 1 is of UTC and payment 2 of Havana, where the first instant is still of the day before.
    [Test]
    public async Task A_mutation_reads_the_zone_of_another_row() =>
        await AssertSameOnBoth(
            async session =>
            {
                var midnight = Utc(new DateTime(2025, 11, 2, 0, 0, 0));
                await session.AddReceipt(1, 1, midnight);
                await session.AddReceipt(2, 2, midnight);
                await session.AddReceipt(3, 1, null);
                await session.AddReceipt(4, null, midnight);

                await session.DropReceiptsThere(Day);

                return [Ids((await session.AllReceipts()).Select(x => x.Id))];
            },
            "2 3 4"
        );

    [Test]
    public async Task A_bounded_update_and_a_collection_have_the_rows_of_the_day() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddClosing(1, 1, null);
                await session.AddClosing(2, 2, null);
                var due = new DateOnly(2000, 1, 1);
                await session.MoveFirst(Havana, Day, due);

                return
                [
                    Ids((await session.DueOn(due)).Select(x => x.Id)),
                    .. (await session.ClosingsWithPayments(Havana, Day)).Select(x =>
                        $"{x.Id} {x.Payments.Count}"
                    ),
                ];
            },
            "57 58",
            "1 50",
            "2 0"
        );

    // No row is near that day, so the index gives none to read the zone for. It was refused at the first row.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_unknown_zone_is_refused_where_no_row_is_near_the_day(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);
        var far = new DateOnly(1950, 1, 1);
        const string Nowhere = "America/Nowhere";

        Func<Task>[] calls =
        [
            async () => await session.PaidOn(Nowhere, far),
            async () => await session.DaysOfTenant(1, Nowhere, far),
            async () => await session.MoveDay(Nowhere, far, far),
            async () => await session.MoveFirst(Nowhere, far, far),
            async () => await session.DropDay(1, Nowhere, far),
        ];

        await AssertRefused(calls);

        // A filter that is off asks nothing of the zone.
        await Assert.That((await session.PaidSinceIf(Nowhere, null)).Count).IsEqualTo(147);
    }

    // A side that a 'when' leaves open reaches the end of the calendar, so there is no row there in this one.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_unknown_zone_is_refused_under_a_when_and_beside_other_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPayment(1, 1, Utc(new DateTime(2025, 11, 2, 0, 0, 0)), "UTC", null);
        await session.AddReceipt(1, 1, null);
        var far = new DateOnly(1950, 1, 1);
        // The closing is after every payment, so that a count since its day has no row within the bounds either.
        await session.AddClosing(1, 1, new DateOnly(2100, 1, 1));
        const string Nowhere = "America/Nowhere";

        await AssertRefused(
            async () => await session.PaidBetween(Nowhere, null, far),
            async () => await session.PaidSinceIf(Nowhere, new DateOnly(2100, 1, 1)),
            async () => await session.ReceiptsOn(Nowhere, far),
            async () => await session.ClosingsWithPayments(Nowhere, far),
            async () => await session.PaymentsOfClosings(Nowhere),
            async () => await session.DropReceipts(Nowhere, far)
        );

        await Assert.That((await session.AllReceipts()).Count).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_unknown_zone_is_refused_where_the_table_is_empty(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var far = new DateOnly(1950, 1, 1);
        const string Nowhere = "America/Nowhere";

        await AssertRefused(
            async () => await session.PaidOn(Nowhere, far),
            async () => await session.MoveDay(Nowhere, far, far),
            async () => await session.DropDay(1, Nowhere, far)
        );

        // The condition of this 'delete' is inside an 'EXISTS' over its row. There is no row, so nothing is asked of the
        // zone, and nothing is written.
        await session.DropReceipts(Nowhere, far);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_unknown_zone_of_a_query_or_of_a_value_around_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);
        await session.AddPayment(2000, 9, null, "America/Nowhere", null);
        await session.AddClosing(1, 1, null);
        var far = new DateOnly(1950, 1, 1);

        await AssertRefused(
            async () => await session.PaidOnOfSome(far),
            async () => await session.ClosingsInAZone(far, "America/Nowhere")
        );
    }

    [Test]
    [Arguments("postgres", "of")]
    [Arguments("sqlite", "of")]
    [Arguments("postgres", "computed")]
    [Arguments("sqlite", "computed")]
    [Arguments("postgres", "delete")]
    [Arguments("sqlite", "delete")]
    public async Task The_index_of_the_instant_is_read(string provider, string unit)
    {
        var isPostgres = provider == "postgres";
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var factory = isPostgres
            ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
            : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

        await using var session = await factory.OpenSessionAsync();

        await (
            unit switch
            {
                "of" => Run(async () => await session.OfTenantOn(1, Havana, Day)),
                "computed" => Run(async () => await session.DaysOfTenant(1, Havana, Day)),
                _ => Run(async () => await session.DropDay(1, Havana, Day)),
            }
        );

        var plan = isPostgres
            ? string.Join(
                '\n',
                await harness.RowsAsync(
                    "SET enable_seqscan = off; EXPLAIN " + WithValues(log.Entries[^1].Sql)
                )
            )
            : await SqlitePlanAsync(harness.ConnectionString, log.Entries[^1].Sql);

        await Assert
            .That(plan)
            .Matches(
                isPostgres
                    ? @"Index Cond: \(\(tenant = 1\) AND \(paid_at >= .*\) AND \(paid_at <= .*\)\)"
                    : @"tenant_paid_at_idx \(tenant=\? AND paid_at>\? AND paid_at<\?\)"
            );
    }

    // A counter of each zone, one of none, and one of a branch without payments (#307).
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_collection_reads_the_zone_of_its_own_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);
        await AddCountersAsync(session);
        var differences = new List<string>();

        foreach (var day in Days)
        {
            var ordered = Counters(await session.BusiestCounters(day));
            var judgedOrder = Counters(await session.BusiestCountersJudged(day));
            var joined = Counters(await session.CountersByPayments(day));
            var judgedJoin = Counters(await session.CountersByPaymentsJudged(day));

            if (ordered != judgedOrder || joined != judgedJoin)
            {
                differences.Add($"{day:O}: {ordered} | {judgedOrder} | {joined} | {judgedJoin}");
            }
        }

        await Assert.That(string.Join('\n', differences)).IsEqualTo(string.Empty);

        await Assert
            .That(Counters(await session.CountersByPayments(Day)))
            .IsEqualTo("1: 1=48 2=50 3=48 4=48 5=48 6=0; 2: 7=0");

        await Assert
            .That(Counters(await session.BusiestCounters(Day)))
            .IsEqualTo("1: 2 1 3 4 5 6; 2: 7");
    }

    // The planner has enough rows to choose, and reads the whole table where the instant has no bounds.
    [Test]
    [Arguments("postgres", "order")]
    [Arguments("sqlite", "order")]
    [Arguments("postgres", "join")]
    [Arguments("sqlite", "join")]
    public async Task The_index_of_the_instant_is_read_in_a_collection(string provider, string unit)
    {
        var isPostgres = provider == "postgres";
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var factory = isPostgres
            ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
            : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

        await using var session = await factory.OpenSessionAsync();

        await (
            unit switch
            {
                "order" => Run(async () => await session.BusiestCounters(Day)),
                _ => Run(async () => await session.CountersByPayments(Day)),
            }
        );

        var sql = log.Entries[^1].Sql;

        var plan = isPostgres
            ? string.Join(
                '\n',
                await harness.RowsAsync(
                    ManyPayments + "EXPLAIN " + sql.Replace("$1", $"DATE '{Day:O}'")
                )
            )
            : await SqlitePlanAsync(harness.ConnectionString, sql);

        await Assert
            .That(plan)
            .Matches(
                isPostgres
                    ? @"Index Cond: \(\(tenant = k\.branch_id\) AND \(paid_at >= .*\) AND \(paid_at <= .*\)\)"
                    : @"tenant_paid_at_idx \(tenant=\? AND paid_at>\? AND paid_at<\?\)"
            );
    }

    private static async Task AddCountersAsync(ISession session)
    {
        await session.AddBranch(1);
        await session.AddBranch(2);

        for (var i = 0; i < Zones.Length; i++)
        {
            await session.AddCounter(i + 1, 1, Zones[i]);
        }

        await session.AddCounter(6, 1, null);
        await session.AddCounter(7, 2, Havana);

        // One closing for each number of payments that a day may have.
        for (var i = 0; i <= 50; i++)
        {
            await session.AddClosing(i, 1, null);
        }
    }

    private static string Counters(IEnumerable<BusiestCountersResult> branches) =>
        string.Join("; ", branches.Select(x => $"{x.Id}: {Ids(x.Counters)}"));

    private static string Counters(IEnumerable<BusiestCountersJudgedResult> branches) =>
        string.Join("; ", branches.Select(x => $"{x.Id}: {Ids(x.Counters)}"));

    private static string Counters(IEnumerable<CountersByPaymentsResult> branches) =>
        string.Join(
            "; ",
            branches.Select(x =>
                $"{x.Id}: {Counts(x.Counters.Select(counter => (counter.Id, counter.Paid)))}"
            )
        );

    private static string Counters(IEnumerable<CountersByPaymentsJudgedResult> branches) =>
        string.Join(
            "; ",
            branches.Select(x =>
                $"{x.Id}: {Counts(x.Counters.Select(counter => (counter.Id, counter.Paid)))}"
            )
        );

    // The rows of a join come in no order.
    private static string Counts(IEnumerable<(int Id, int Paid)> counters) =>
        string.Join(' ', counters.OrderBy(x => x.Id).Select(x => $"{x.Id}={x.Paid}"));

    private static async Task Run(Func<Task> call) => await call();

    // Each call is judged, and those that are not refused are named by their place.
    private static async Task AssertRefused(params Func<Task>[] calls)
    {
        var accepted = new List<int>();

        for (var i = 0; i < calls.Length; i++)
        {
            try
            {
                await calls[i]();
                accepted.Add(i);
            }
            catch (DbException refusal) when (refusal.Message.Contains("not recognized")) { }
        }

        await Assert.That(string.Join(' ', accepted)).IsEqualTo(string.Empty);
    }

    // The zone may come before the tenant, and is the one that 'AT TIME ZONE' takes.
    private static string WithValues(string sql)
    {
        const string InZone = "AT TIME ZONE $";
        var zone = sql[sql.IndexOf(InZone, StringComparison.Ordinal) + InZone.Length];
        var tenant = zone == '1' ? '2' : '1';

        return sql.Replace($"${zone}", $"'{Havana}'")
            .Replace($"${tenant}", "1")
            .Replace("$3", $"DATE '{Day:O}'");
    }

    // A connection of its own has none of the functions of the provider, which a plan only looks for.
    private static async Task<string> SqlitePlanAsync(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        connection.CreateFunction("goodb_in_zone", static (string? at, string? _) => at);

        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        await using var reader = await command.ExecuteReaderAsync();
        var plan = new List<string>();

        while (await reader.ReadAsync())
        {
            plan.Add(reader.GetString(3));
        }

        return string.Join('\n', plan);
    }

    private static async Task AssertSameOnBoth(
        Func<ISession, Task<IReadOnlyList<string>>> scenario,
        params string[] expected
    )
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await OpenAsync(harness);

            return await scenario(session);
        });

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    // Three days, one payment every half an hour from 2025-11-01 00:00 in UTC, and what has no neighbour.
    private static async Task<ISession> OpenAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();
        var first = new DateTime(2025, 11, 1, 0, 0, 0, DateTimeKind.Utc);

        for (var i = 0; i < 144; i++)
        {
            await session.AddPayment(
                i + 1,
                1,
                first.AddMinutes(30 * i),
                Zones[i % Zones.Length],
                null
            );
        }

        await session.AddPayment(1001, 1, Utc(DateTime.MinValue), "UTC", null);
        await session.AddPayment(1002, 1, Utc(DateTime.MaxValue), "UTC", null);
        await session.AddPayment(1003, 1, null, "UTC", null);

        return session;
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static string Ids(IEnumerable<int> ids) =>
        string.Join(' ', ids.Select(x => x.ToString(CultureInfo.InvariantCulture)));

    private static string Text(IEnumerable<int> ids)
    {
        var all = ids.ToList();

        return $"{all.Count} from {all[0]} to {all[^1]}";
    }
}
