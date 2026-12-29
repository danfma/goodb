using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Calendar;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A <c>DateTime</c> is an instant: stored in UTC, read back in UTC, and the same on both databases, whatever
/// the path it takes.
/// </summary>
public sealed class DateTimeConformanceTests
{
    private static readonly DateTime Ten = new(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Noon = new(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task Local_value_is_stored_as_the_instant_it_stands_for()
    {
        await Assert.That(TimeZoneInfo.Local.GetUtcOffset(Ten)).IsEqualTo(TimeSpan.FromHours(-3));

        await AssertSameOnBoth(
            async session =>
            {
                await session.AddHost(1, Ten.ToLocalTime());
                await session.AddMeeting(1, Noon.ToLocalTime(), 1);

                return
                [
                    await Describe(session.MeetingsInOrder()),
                    await Describe(session.MeetingsAt(Noon)),
                    await Describe(session.MeetingsAt(Noon.ToLocalTime())),
                    await Describe(session.SearchMeetings(Noon.ToLocalTime())),
                    await Describe(session.MeetingsOfHostsSince(Ten.ToLocalTime())),
                ];
            },
            "1@2024-01-01T12:00:00.0000000Z",
            "1@2024-01-01T12:00:00.0000000Z",
            "1@2024-01-01T12:00:00.0000000Z",
            "1@2024-01-01T12:00:00.0000000Z",
            "1@2024-01-01T12:00:00.0000000Z"
        );
    }

    [Test]
    public async Task Every_path_reads_the_same_instant_to_the_microsecond()
    {
        var precise = Noon.AddTicks(1234567);
        var old = new DateTime(1969, 7, 20, 20, 17, 40, DateTimeKind.Utc).AddTicks(9999999);

        await AssertSameOnBoth(
            async session =>
            {
                await session.AddHost(1, old);
                var returned = await session.AddHostAndMeeting(2, precise, 2, precise);
                await session.AddMeeting(1, precise, 1);

                var entity = await session.GetAsync(new MeetingKey(1));
                var card = (await session.MeetingCard(1).ToListAsync()).Single();
                var times = (await session.MeetingTimes(1).ToListAsync()).Single();
                var host = (await session.HostMeetings(1).ToListAsync()).Single();

                return
                [
                    Text(returned),
                    Text(entity!.At),
                    Text(card.At),
                    Text(card.Host.Since),
                    Text(times.At),
                    Text(times.Since),
                    Text(host.Since),
                    Text(host.Meetings.Single().At),
                    await Describe(session.MeetingsAt(precise)),
                ];
            },
            "2024-01-01T12:00:00.1234560Z",
            "2024-01-01T12:00:00.1234560Z",
            "2024-01-01T12:00:00.1234560Z",
            "1969-07-20T20:17:40.9999990Z",
            "2024-01-01T12:00:00.1234560Z",
            "1969-07-20T20:17:40.9999990Z",
            "1969-07-20T20:17:40.9999990Z",
            "2024-01-01T12:00:00.1234560Z",
            "1@2024-01-01T12:00:00.1234560Z 2@2024-01-01T12:00:00.1234560Z"
        );
    }

    [Test]
    public async Task Order_and_ranges_are_chronological()
    {
        var instants = new[]
        {
            Noon,
            Noon.AddTicks(10),
            Noon.AddMilliseconds(500),
            Noon.AddSeconds(-1),
            Noon.AddSeconds(1),
            Noon.AddYears(-30),
        };

        await AssertSameOnBoth(
            async session =>
            {
                await session.AddHost(1, Ten);

                for (var i = 0; i < instants.Length; i++)
                {
                    await session.AddMeeting(i, instants[i], 1);
                }

                return
                [
                    await Ids(session.MeetingsInOrder()),
                    await Ids(session.MeetingsBefore(Noon)),
                    await Ids(session.MeetingsUntil(Noon)),
                    await Ids(session.MeetingsAfter(Noon)),
                    await Ids(session.MeetingsFrom(Noon)),
                ];
            },
            "5 3 0 1 2 4",
            "3 5",
            "0 3 5",
            "1 2 4",
            "0 1 2 4"
        );
    }

    [Test]
    public async Task Now_is_an_instant_like_the_ones_the_application_writes()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddHost(1, Ten);
                await session.AddMeeting(1, DateTime.Now.AddMinutes(-5), 1);
                await session.AddMeetingNow(2, 1);
                await session.AddMeeting(3, DateTime.UtcNow.AddMinutes(5), 1);

                var now = (await session.GetAsync(new MeetingKey(2)))!.At;
                var isClose = (DateTime.UtcNow - now).Duration() < TimeSpan.FromMinutes(1);

                return
                [
                    $"{now.Kind} {isClose}",
                    await Ids(session.MeetingsInOrder()),
                    await Ids(session.MeetingsAt(now)),
                    await Ids(session.MeetingsFrom(now)),
                ];
            },
            "Utc True",
            "1 2 3",
            "2",
            "2 3"
        );
    }

    [Test]
    public async Task Literal_is_the_instant_its_offset_says()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddHost(1, Ten);
                await session.AddMeetingLiteral(1, 1);

                return [await Describe(session.MeetingsAt(Ten.AddHours(3).AddTicks(1234560)))];
            },
            "1@2024-01-01T13:00:00.1234560Z"
        );
    }

    [Test]
    public async Task Unspecified_value_is_refused_and_nothing_is_stored()
    {
        var unspecified = new DateTime(2024, 1, 1, 12, 0, 0);

        await AssertSameOnBoth(
            async session =>
            {
                await session.AddHost(1, Ten);

                var refusals = new List<string>
                {
                    await Refusal(async () => await session.AddMeeting(1, unspecified, 1)),
                    await Refusal(async () => await session.MeetingsAt(unspecified).ToListAsync()),
                    await Refusal(async () =>
                        await session.SearchMeetings(unspecified).ToListAsync()
                    ),
                    await Refusal(async () =>
                        await session.AddHostAndMeeting(2, Ten, 2, unspecified)
                    ),
                };

                // The mutation with bindings was refused before its first statement, so this one commits.
                await using (var transaction = await session.BeginTransactionAsync())
                {
                    refusals.Add(
                        await Refusal(async () =>
                            await session.AddHostAndMeeting(3, Ten, 3, unspecified)
                        )
                    );

                    await session.AddHost(4, Ten);
                    await transaction.CommitAsync();
                }

                refusals.Add(await Ids(session.MeetingsInOrder()));

                refusals.Add(
                    string.Join(
                        ' ',
                        new[]
                        {
                            await session.GetAsync(new HostKey(2)),
                            await session.GetAsync(new HostKey(3)),
                            await session.GetAsync(new HostKey(4)),
                        }.Select(x => x?.Id.ToString(CultureInfo.InvariantCulture) ?? "-")
                    )
                );

                return refusals;
            },
            "refused",
            "refused",
            "refused",
            "refused",
            "refused",
            "",
            "- - 4"
        );
    }

    [Test]
    public async Task Constraint_literals_bound_the_instants()
    {
        var first = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var last = new DateTime(2030, 1, 1, 3, 0, 0, DateTimeKind.Utc);

        await AssertSameOnBoth(
            async session =>
                [
                    await Outcome(async () => await session.AddBooking(1, first, last)),
                    await Outcome(async () =>
                        await session.AddBooking(2, first.AddTicks(-10), last)
                    ),
                    await Outcome(async () =>
                        await session.AddBooking(3, first, last.AddTicks(10))
                    ),
                    await Outcome(async () => await session.AddBooking(4, last, first)),
                ],
            "stored",
            "rejected",
            "rejected",
            "rejected"
        );
    }

    [Test]
    public async Task Absent_instant_stays_absent()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddReminderTwice(1, 2);

                return (await session.Reminders().ToListAsync())
                    .Select(x =>
                        $"{x.Id} {x.Due?.Kind.ToString() ?? "-"} {x.Copied?.Kind.ToString() ?? "-"}"
                    )
                    .ToList();
            },
            "1 - -",
            "2 - -"
        );
    }

    // PostgreSQL holds these two as -infinity and infinity, where earlier versions also put them.
    [Test]
    public async Task Smallest_and_largest_values_stay_what_they_are()
    {
        var first = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        var last = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);

        await AssertSameOnBoth(
            async session =>
            {
                await session.AddHost(1, first);
                await session.AddMeeting(1, last, 1);
                await session.AddMeeting(2, last.AddTicks(-5), 1);

                var card = (await session.MeetingCard(1).ToListAsync()).Single();
                var host = (await session.HostMeetings(1).ToListAsync()).Single();

                return
                [
                    $"{card.Host.Since == first} {card.At == last}",
                    $"{host.Since == first} {host.Meetings.All(x => x.At == last)}",
                    await Ids(session.MeetingsAt(last)),
                ];
            },
            "True True",
            "True True",
            "1 2"
        );
    }

    [Test]
    public async Task Infinity_stored_in_PostgreSQL_is_still_found_and_read()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await using (var connection = new Npgsql.NpgsqlConnection(harness.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();

            command.CommandText = """
                INSERT INTO "calendar"."host" ("id", "since") VALUES (1, '-infinity');
                INSERT INTO "calendar"."meeting" ("id", "at", "host_id") VALUES (1, 'infinity', 1);
                """;

            await command.ExecuteNonQueryAsync();
        }

        await using var session = await harness.Factory.OpenSessionAsync();
        var last = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);
        var found = (await session.MeetingsAt(last).ToListAsync()).Single();
        var host = (await session.HostMeetings(1).ToListAsync()).Single();

        await Assert.That(found.At).IsEqualTo(last);
        await Assert.That(host.Since).IsEqualTo(DateTime.MinValue);
        await Assert.That(host.Meetings.Single().At).IsEqualTo(last);
        await Assert.That(host.Meetings.Single().At.Kind).IsEqualTo(DateTimeKind.Utc);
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

    // "O" ends in Z only for Kind=Utc, so the text shows the kind as well as the instant.
    private static string Text(DateTime value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static async Task<string> Describe(IAsyncEnumerable<Meeting> meetings) =>
        string.Join(' ', (await meetings.ToListAsync()).Select(x => $"{x.Id}@{Text(x.At)}"));

    private static async Task<string> Ids(IAsyncEnumerable<Meeting> meetings) =>
        string.Join(' ', (await meetings.ToListAsync()).Select(x => x.Id));

    private static async Task<string> Refusal(Func<Task> action)
    {
        try
        {
            await action();

            return "accepted";
        }
        catch (ArgumentException exception)
            when (exception.Message.Contains("DateTime.SpecifyKind", StringComparison.Ordinal))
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
