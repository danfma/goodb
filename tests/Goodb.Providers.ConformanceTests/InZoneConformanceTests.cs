using System.Data.Common;
using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.DayBook;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 093: both databases say the same time and the same day of an instant in a time zone, also where the rules of
/// the zone changed: São Paulo had daylight saving time in 2018, and has none in 2026.
/// </summary>
public sealed class InZoneConformanceTests
{
    private const string SaoPaulo = "America/Sao_Paulo";

    [Test]
    public async Task Sales_are_added_by_the_day_of_a_place() =>
        await AssertSameOnBoth(
            async session =>
                [
                    .. (await session.SalesByDay(SaoPaulo)).Select(x =>
                        $"{Text(x.Day)} {(int)x.Total}"
                    ),
                    .. (await session.SalesByDay("UTC")).Select(x =>
                        $"{Text(x.Day)} {(int)x.Total}"
                    ),
                ],
            "2018-01-14 10",
            "2018-07-14 20",
            "2026-01-14 30",
            "2026-01-15 40",
            "2018-01-15 10",
            "2018-07-15 20",
            "2026-01-15 70"
        );

    [Test]
    public async Task The_zone_is_a_parameter_a_member_or_a_literal() =>
        await AssertSameOnBoth(
            async session =>
                (await session.WallTimes("Asia/Tokyo")).Select(x =>
                    $"{x.Id} {Text(x.Given)} {Text(x.Own)} {Text(x.Literal)} {x.Hour}"
                ),
            "1 2018-01-15T10:30:00.0000000 - 2018-01-14T23:30:00.0000000 7",
            "2 2018-07-15T11:30:00.0000000 2018-07-15T08:00:00.0000000 2018-07-14T23:30:00.0000000 8",
            "3 2026-01-15T11:59:59.9999990 2026-01-15T02:59:59.9999990 2026-01-14T23:59:59.9999990 8",
            "4 2026-01-15T12:00:00.0000000 2026-01-14T22:00:00.0000000 2026-01-15T00:00:00.0000000 8"
        );

    [Test]
    public async Task The_zone_is_a_value_of_the_session() =>
        await AssertSameOnBoth(
            async session =>
                (await session.TimesOfTheSession()).Select(x => $"{x.Id} {Text(x.At)}"),
            "1 2018-01-15T00:30:00.0000000",
            "2 2018-07-15T02:30:00.0000000",
            "3 2026-01-15T01:59:59.9999990",
            "4 2026-01-15T02:00:00.0000000"
        );

    [Test]
    public async Task Rows_are_filtered_by_the_day_of_a_place() =>
        await AssertSameOnBoth(
            async session =>
            {
                var day = new DateOnly(2026, 1, 15);
                var noon = new DateTime(2020, 1, 1, 12, 0, 0);

                return
                [
                    string.Join(' ', (await session.SoldOn(day, SaoPaulo)).Select(x => x.Id)),
                    string.Join(' ', (await session.SoldOn(day, "UTC")).Select(x => x.Id)),
                    string.Join(' ', (await session.SoldBefore(noon, SaoPaulo)).Select(x => x.Id)),
                    string.Join(' ', (await session.SoldBefore(noon, null)).Select(x => x.Id)),
                ];
            },
            "4",
            "3 4",
            "1 2",
            ""
        );

    [Test]
    public async Task A_mutation_writes_the_day_of_a_place() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.BookDay(1, SaoPaulo);

                return [Text((await session.GetAsync(new SaleKey(1)))!.Day)];
            },
            "2018-01-14"
        );

    [Test]
    [Arguments("postgres", "America/Sao_Paolo")]
    [Arguments("sqlite", "America/Sao_Paolo")]
    [Arguments("postgres", "E. South America Standard Time")]
    [Arguments("sqlite", "E. South America Standard Time")]
    [Arguments("sqlite", "CET")]
    [Arguments("sqlite", "BRT")]
    [Arguments("sqlite", "-03:00")]
    [Arguments("sqlite", "../zoneinfo/UTC")]
    [Arguments("sqlite", "")]
    public async Task An_unknown_name_fails_the_statement(string provider, string zone)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);

        await Assert
            .That(async () => await session.SalesByDay(zone))
            .Throws<DbException>()
            .WithMessageContaining("not recognized");
    }

    private static async Task AssertSameOnBoth(
        Func<ISession, Task<IEnumerable<string>>> scenario,
        params string[] expected
    )
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await OpenAsync(harness);

            return [.. await scenario(session)];
        });

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    private static async Task<ISession> OpenAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync(
            new DayBookSessionValues { Tz = "Atlantic/Azores" }
        );

        await AddAsync(session, 1, new DateTime(2018, 1, 15, 1, 30, 0), null, 10);
        await AddAsync(session, 2, new DateTime(2018, 7, 15, 2, 30, 0), "Asia/Kolkata", 20);
        await AddAsync(session, 3, new DateTime(2026, 1, 15, 3, 0, 0).AddTicks(-10), "UTC", 30);
        await AddAsync(session, 4, new DateTime(2026, 1, 15, 3, 0, 0), "America/New_York", 40);

        return session;
    }

    private static async Task AddAsync(
        ISession session,
        int id,
        DateTime soldAt,
        string? zone,
        decimal amount
    ) =>
        await session.AddSale(
            id,
            DateTime.SpecifyKind(soldAt, DateTimeKind.Utc),
            zone,
            new DateTime(2000, 1, 1),
            null,
            new DateOnly(2000, 1, 1),
            null,
            amount
        );

    private static string Text(DateOnly value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // "O" ends in neither Z nor an offset only for a time without a kind.
    private static string Text(DateTime? value) =>
        value?.ToString("O", CultureInfo.InvariantCulture) ?? "-";
}
