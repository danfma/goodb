using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.DayBook;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 093: both databases read the same members of a <c>Date</c> and of a <c>LocalDateTime</c>.</summary>
public sealed class MomentMemberConformanceTests
{
    private static readonly DateTime Instant = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime LeapNight = new(2024, 2, 29, 23, 59, 59);
    private static readonly DateTime NewYear = new(2025, 1, 1, 0, 0, 0);

    [Test]
    public async Task The_members_of_a_wall_clock_time_are_the_same_on_both() =>
        await AssertSameOnBoth(
            async session =>
                (await session.WallMembers()).Select(x =>
                    Line(x.Id, Text(x.Date), Text(x.Time), x.Year, x.Month, x.Day, x.Hour)
                ),
            "1 2024-02-29 23:59:59.9999990 2024 2 29 23",
            "2 2025-01-01 00:00:00.0000000 2025 1 1 0",
            "3 2025-01-01 09:05:00.5000000 2025 1 1 9"
        );

    [Test]
    public async Task The_members_of_a_missing_value_are_missing() =>
        await AssertSameOnBoth(
            async session =>
                (await session.MissingMembers()).Select(x =>
                    Line(x.Id, Text(x.Date), Text(x.Time), x.Hour, x.Year)
                ),
            "1 - - - -",
            "2 2025-01-01 10:00:00.0000000 10 2030",
            "3 - - - -"
        );

    [Test]
    public async Task The_members_of_a_date_are_the_same_on_both() =>
        await AssertSameOnBoth(
            async session =>
                (await session.DateMembers()).Select(x => Line(x.Id, x.Year, x.Month, x.Day)),
            "1 2024 12 31",
            "2 2025 1 2",
            "3 987 6 5"
        );

    [Test]
    public async Task A_member_is_read_through_a_reference_and_a_let() =>
        await AssertSameOnBoth(
            async session =>
                (await session.RefundDays()).Select(x => Line(x.Id, Text(x.Date), x.Month)),
            "7 2024-02-29 2"
        );

    [Test]
    public async Task A_member_of_the_date_of_a_time_is_read_without_parentheses() =>
        await AssertSameOnBoth(
            async session =>
                (await session.YearsOfRefunds()).Select(x => Line(x.Id, x.Own, x.Named)),
            "7 2024 2"
        );

    [Test]
    public async Task A_member_is_compared_with_a_value_of_its_type() =>
        await AssertSameOnBoth(
            async session =>
                [
                    string.Join(' ', (await session.SalesAt(new TimeOnly(0, 0))).Select(x => x.Id)),
                    string.Join(
                        ' ',
                        (await session.SalesAt(new TimeOnly(9, 5, 0, 500))).Select(x => x.Id)
                    ),
                    string.Join(
                        ' ',
                        (await session.SalesOn(new DateOnly(2025, 1, 1))).Select(x => x.Id)
                    ),
                    string.Join(
                        ' ',
                        (await session.SalesInYearOf(new DateOnly(2024, 1, 1))).Select(x => x.Id)
                    ),
                    string.Join(
                        ' ',
                        (await session.SalesAfterHour(NewYear.AddHours(9))).Select(x => x.Id)
                    ),
                ],
            "2",
            "3",
            "2 3",
            "1",
            "1 3"
        );

    [Test]
    public async Task Rows_are_grouped_by_a_month_and_by_a_day() =>
        await AssertSameOnBoth(
            async session =>
                [
                    .. (await session.SalesByMonth()).Select(x =>
                        Line(x.Year, x.Month, (int)x.Total)
                    ),
                    .. (await session.YearsOfDays()).Select(x =>
                        Line(Text(x.Day), x.Year, x.Count)
                    ),
                ],
            "2024 2 10",
            "2025 1 50",
            "2024-02-29 2024 1",
            "2025-01-01 2025 2"
        );

    [Test]
    public async Task A_mutation_writes_the_date_of_a_wall_clock_time() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AlignDay(1);
                await session.AlignDay(2);

                var first = await session.GetAsync(new SaleKey(1));
                var second = await session.GetAsync(new SaleKey(2));

                return
                [
                    Line(Text(first!.Day), Text(first.Due)),
                    Line(Text(second!.Day), Text(second.Due)),
                ];
            },
            "2024-02-29 -",
            "2025-01-01 2025-01-01"
        );

    private static async Task AssertSameOnBoth(
        Func<ISession, Task<IEnumerable<string>>> scenario,
        params string[] expected
    )
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await SeedAsync(session);

            return [.. await scenario(session)];
        });

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    private static async Task SeedAsync(ISession session)
    {
        await session.AddSale(
            1,
            Instant,
            null,
            LeapNight.AddTicks(9_999_990),
            null,
            new DateOnly(2024, 12, 31),
            null,
            10
        );

        await session.AddSale(
            2,
            Instant,
            null,
            NewYear,
            NewYear.AddHours(10),
            new DateOnly(2025, 1, 2),
            new DateOnly(2030, 5, 6),
            20
        );

        await session.AddSale(
            3,
            Instant,
            null,
            NewYear.AddHours(9).AddMinutes(5).AddMilliseconds(500),
            null,
            new DateOnly(987, 6, 5),
            null,
            30
        );

        await session.AddRefund(7, 1);
    }

    private static string Line(params object?[] values) =>
        string.Join(
            ' ',
            values.Select(x => x is null ? "-" : Convert.ToString(x, CultureInfo.InvariantCulture))
        );

    private static string? Text(DateOnly? value) =>
        value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Text(TimeOnly? value) =>
        value?.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
}
