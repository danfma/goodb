using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Agenda;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A <c>LocalDateTime</c> is what a clock on a wall shows: stored as written, read back with no kind, and the same
/// on both databases, whatever the path it takes. The tests run three hours behind UTC, so a conversion shows.
/// </summary>
public sealed class LocalDateTimeConformanceTests
{
    private static readonly DateTime Nine = new(2024, 1, 1, 9, 0, 0);
    private static readonly DateTime Ten = new(2024, 1, 1, 10, 0, 0);
    private static readonly DateTime Noon = new(2024, 1, 1, 12, 0, 0);

    [Test]
    public async Task Every_path_reads_what_was_written_to_the_microsecond_without_a_kind()
    {
        var at = Ten.AddTicks(1234567);
        var opens = Nine.AddTicks(9999999);

        await AssertSameOnBoth(
            async session =>
            {
                await session.AddShop(1, opens);
                var returned = await session.AddShopAndVisit(2, opens, 2, at);
                await session.AddVisit(1, at, 1);
                await session.MoveVisit(at, Noon.AddTicks(7654321));

                var entity = await session.GetAsync(new VisitKey(1));
                var card = (await session.VisitCard(1).ToListAsync()).Single();
                var times = (await session.VisitTimes(1).ToListAsync()).Single();
                var columns = (await session.VisitColumns(1).ToListAsync()).Single();
                var into = (await session.VisitInto(1).ToListAsync()).Single();
                var shop = (await session.ShopVisits(1).ToListAsync()).Single();
                var element = shop.Visits.Single();

                return
                [
                    Text(returned),
                    $"{Text(entity!.At)} {Text(entity.Ends)}",
                    $"{Text(card.At)} {Text(card.Ends)} {Text(card.Shop.Opens)}",
                    $"{Text(times.At)} {Text(times.Ends)} {Text(times.Opens)}",
                    $"{Text(columns.At)} {Text(columns.Ends)}",
                    $"{Text(into.At)} {Text(into.Ends)}",
                    $"{Text(shop.Opens)} {Text(element.At)} {Text(element.Ends)}",
                    await Describe(session.VisitsAt(at)),
                ];
            },
            "2024-01-01T10:00:00.1234560",
            "2024-01-01T10:00:00.1234560 2024-01-01T12:00:00.7654320",
            "2024-01-01T10:00:00.1234560 2024-01-01T12:00:00.7654320 2024-01-01T09:00:00.9999990",
            "2024-01-01T10:00:00.1234560 2024-01-01T12:00:00.7654320 2024-01-01T09:00:00.9999990",
            "2024-01-01T10:00:00.1234560 2024-01-01T12:00:00.7654320",
            "2024-01-01T10:00:00.1234560 2024-01-01T12:00:00.7654320",
            "2024-01-01T09:00:00.9999990 2024-01-01T10:00:00.1234560 2024-01-01T12:00:00.7654320",
            "1@2024-01-01T10:00:00.1234560 2@2024-01-01T10:00:00.1234560"
        );
    }

    [Test]
    public async Task Order_ranges_and_optional_filters_follow_the_clock()
    {
        var times = new[]
        {
            Noon,
            Noon.AddTicks(10),
            Noon.AddMilliseconds(500),
            Noon.AddSeconds(-1),
            Noon.AddSeconds(1),
            Noon.AddYears(-20),
        };

        await AssertSameOnBoth(
            async session =>
            {
                await session.AddShop(1, Nine);

                for (var i = 0; i < times.Length; i++)
                {
                    await session.AddVisit(i, times[i], 1);
                }

                return
                [
                    await Ids(session.VisitsInOrder()),
                    await Ids(session.VisitsAfter(Noon)),
                    await Ids(session.SearchVisits(Noon)),
                    await Ids(session.SearchVisits()),
                    await Ids(session.VisitsOfShopsOpening(Nine)),
                ];
            },
            "5 3 0 1 2 4",
            "1 2 4",
            "0",
            "0 1 2 3 4 5",
            "0 1 2 3 4 5"
        );
    }

    [Test]
    public async Task With_binding_literal_and_returning_keep_the_clock()
    {
        await AssertSameOnBoth(
            async session =>
            {
                var copied = await session.CopyOpening(1, Nine, 1);
                await session.AddVisitLiteral(2, 1);
                var dropped = (await session.DropVisitsAt(Nine)).Single();

                return
                [
                    Text(copied.At),
                    await Describe(session.VisitsInOrder()),
                    $"{dropped.Id}@{Text(dropped.At)}",
                ];
            },
            "2024-01-01T09:00:00.0000000",
            "2@2024-01-01T09:00:00.1234560",
            "1@2024-01-01T09:00:00.0000000"
        );
    }

    [Test]
    public async Task Wall_clock_key_is_found_and_referenced()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddDay(Nine);
                await session.AddSlot(1, Nine);

                var day = await session.GetAsync(new DayKey(Nine));
                var slot = (await session.SlotsOf(Nine).ToListAsync()).Single();

                return [Text(day!.Starts), Text(slot.Day.Starts)];
            },
            "2024-01-01T09:00:00.0000000",
            "2024-01-01T09:00:00.0000000"
        );
    }

    [Test]
    public async Task Utc_and_local_values_are_refused_and_nothing_is_stored()
    {
        var utc = DateTime.SpecifyKind(Ten, DateTimeKind.Utc);
        var local = DateTime.SpecifyKind(Ten, DateTimeKind.Local);

        await AssertSameOnBoth(
            async session =>
            {
                await session.AddShop(1, Nine);

                var refusals = new List<string>
                {
                    await Refusal(async () => await session.AddVisit(1, utc, 1)),
                    await Refusal(async () => await session.AddVisit(1, local, 1)),
                    await Refusal(async () => await session.VisitsAt(utc).ToListAsync()),
                    await Refusal(async () => await session.SearchVisits(local).ToListAsync()),
                    await Refusal(async () => await session.GetAsync(new DayKey(utc))),
                };

                // The mutation with bindings is refused before its first statement, so this one commits.
                await using (var transaction = await session.BeginTransactionAsync())
                {
                    refusals.Add(
                        await Refusal(async () => await session.AddShopAndVisit(2, Nine, 2, utc))
                    );

                    await session.AddShop(3, Nine);
                    await transaction.CommitAsync();
                }

                refusals.Add(await Ids(session.VisitsInOrder()));
                refusals.Add((await session.GetAsync(new ShopKey(2))) is null ? "-" : "2");

                return refusals;
            },
            "refused",
            "refused",
            "refused",
            "refused",
            "refused",
            "refused",
            "",
            "-"
        );
    }

    [Test]
    public async Task Constraint_literals_bound_the_clock()
    {
        var first = new DateTime(2000, 1, 1);
        var last = new DateTime(2030, 1, 1);

        await AssertSameOnBoth(
            async session =>
                [
                    await Outcome(async () => await session.AddShop(1, first)),
                    await Outcome(async () => await session.AddShop(2, first.AddTicks(-10))),
                    await Outcome(async () => await session.AddVisit(1, last, 1)),
                    await Outcome(async () => await session.AddVisit(2, last.AddTicks(10), 1)),
                ],
            "stored",
            "rejected",
            "stored",
            "rejected"
        );
    }

    [Test]
    public async Task Absent_value_stays_absent()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddShop(1, Nine);
                await session.AddVisit(1, Ten, 1);
                var copied = await session.CopyAbsentEnd(2, 3, Noon, 1);

                var entity = await session.GetAsync(new VisitKey(1));
                var card = (await session.VisitCard(1).ToListAsync()).Single();
                var shop = (await session.ShopVisits(1).ToListAsync()).Single();

                return
                [
                    $"{Text(copied)} {Text(entity!.Ends)} {Text(card.Ends)} {Text(shop.Visits.Single(x => x.Id == 1).Ends)}",
                ];
            },
            "- - - -"
        );
    }

    [Test]
    public async Task List_optional_and_relationship_filters_compare_the_clock_as_written()
    {
        var later = Noon.AddTicks(10);

        await AssertSameOnBoth(
            async session =>
            {
                await session.AddShop(1, Nine);
                await session.AddShop(2, Ten);
                await session.AddVisit(1, Noon, 1);
                await session.AddVisit(2, later, 1);
                await session.AddVisit(3, Noon, 2);

                var matched = new List<string>
                {
                    await Ids(session.VisitsIn([later, Ten])),
                    await Ids(session.VisitsIn([Noon])),
                    await Ids(session.VisitsIn([])),
                    await Ids(session.VisitsNotIn([Noon])),
                    await Ids(session.VisitsAtWhen()),
                    await Ids(session.VisitsAtWhen(at: Noon)),
                    await Ids(session.VisitsAtWhen(opens: Nine)),
                    await Ids(session.VisitsAtWhen(Noon, Ten)),
                    await Ids(session.VisitsOfShopsOpening(Ten)),
                };

                await session.DropVisitsIn([Noon], Ten);
                matched.Add(await Ids(session.VisitsInOrder()));

                return matched;
            },
            "2",
            "1 3",
            "",
            "2",
            "1 2 3",
            "1 3",
            "1 2",
            "3",
            "3",
            "1 2"
        );
    }

    [Test]
    public async Task Utc_and_local_elements_of_a_list_are_refused()
    {
        var utc = DateTime.SpecifyKind(Ten, DateTimeKind.Utc);
        var local = DateTime.SpecifyKind(Ten, DateTimeKind.Local);

        await AssertSameOnBoth(
            async session =>
                [
                    await Refusal(async () => await session.VisitsIn([Ten, utc]).ToListAsync()),
                    await Refusal(async () => await session.VisitsNotIn([local]).ToListAsync()),
                    await Refusal(async () => await session.DropVisitsIn([utc], Nine)),
                ],
            "refused",
            "refused",
            "refused"
        );
    }

    [Test]
    public async Task Columns_have_no_zone()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var connection = new Npgsql.NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();

        command.CommandText = """
            SELECT data_type FROM information_schema.columns
            WHERE table_schema = 'agenda' AND table_name = 'visit' AND column_name = 'at'
            """;

        await Assert
            .That(await command.ExecuteScalarAsync())
            .IsEqualTo("timestamp without time zone");
    }

    private static async Task AssertSameOnBoth(
        Func<ISession, Task<IReadOnlyList<string>>> scenario,
        params string[] expected
    )
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            return await scenario(session);
        });

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', postgres));
    }

    // "O" ends in neither Z nor an offset only for Kind=Unspecified, so the text shows the kind too.
    private static string Text(DateTime value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static string Text(DateTime? value) => value is { } present ? Text(present) : "-";

    private static async Task<string> Describe(IAsyncEnumerable<Visit> visits) =>
        string.Join(' ', (await visits.ToListAsync()).Select(x => $"{x.Id}@{Text(x.At)}"));

    private static async Task<string> Ids(IAsyncEnumerable<Visit> visits) =>
        string.Join(' ', (await visits.ToListAsync()).Select(x => x.Id));

    private static async Task<string> Refusal(Func<Task> action)
    {
        try
        {
            await action();

            return "accepted";
        }
        catch (ArgumentException exception)
            when (exception.Message.Contains("LocalDateTime", StringComparison.Ordinal))
        {
            return "refused";
        }
    }

    private static async Task<string> Outcome(Func<Task> action)
    {
        try
        {
            await action();

            return "stored";
        }
        catch (System.Data.Common.DbException)
        {
            return "rejected";
        }
    }
}
