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

    // Offsets, texts of POSIX, abbreviations, and files of a machine that are no name of IANA.
    private static readonly string[] NoNames =
    [
        "-03:00",
        "XYZ+3",
        "EST",
        "BRT",
        "CET",
        "cet",
        "America/Nowhere+3",
        "Etc/GMT+13",
        "../zoneinfo/UTC",
        "Factory",
        "localtime",
        "posixrules",
        "posix/UTC",
        "right/UTC",
        "right/America/Sao_Paulo",
        "RIGHT/UTC",
        "",
    ];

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

    // Of the shape of a name, so that the database is the one that does not know it.
    [Test]
    [Arguments("postgres", "America/Sao_Paolo")]
    [Arguments("sqlite", "America/Sao_Paolo")]
    [Arguments("postgres", "America/Nowhere")]
    [Arguments("sqlite", "America/Nowhere")]
    public async Task An_unknown_name_fails_the_statement(string provider, string zone)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);

        await Assert
            .That(async () => await session.SalesByDay(zone))
            .Throws<DbException>()
            .WithMessageContaining("not recognized");
    }

    // One database for all the texts: a database for each would run the server out of locks.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_parameter_that_is_no_name_is_refused_before_it_is_sent(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);
        var taken = new List<string>();

        foreach (var zone in NoNames.Append("E. South America Standard Time"))
        {
            // What generated code throws, and no error of a database.
            try
            {
                await session.SalesByDay(zone);
                taken.Add($"'{zone}' was taken");
            }
            catch (TimeZoneNotFoundException)
            {
                // Refused, as it should be.
            }
            catch (DbException error)
            {
                taken.Add($"'{zone}' was sent: {error.Message}");
            }
        }

        await Assert.That(string.Join('\n', taken)).IsEqualTo(string.Empty);
    }

    // Apart from the others, since a line end would break the name of a test.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_name_with_a_line_end_after_it_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);

        await Assert
            .That(async () => await session.SalesByDay("UTC\n"))
            .Throws<TimeZoneNotFoundException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_of_the_session_that_is_no_name_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync(
            new DayBookSessionValues { Tz = "-03:00" }
        );

        await Assert
            .That(async () => await session.TimesOfTheSession())
            .Throws<TimeZoneNotFoundException>()
            .WithMessageContaining("-03:00");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task No_statement_of_a_mutation_is_sent_with_a_zone_that_is_refused(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);

        await Assert
            .That(async () => await session.AddAndBook(1, "-03:00"))
            .Throws<TimeZoneNotFoundException>();

        await Assert.That(await session.Refunds()).IsEmpty();

        // The same mutation writes with a name, so that what is above says something.
        await session.AddAndBook(1, SaoPaulo);
        await Assert.That((await session.Refunds()).Count).IsEqualTo(1);
    }

    // The binding holds what the caller gave, so the zone is the parameter itself.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_parameter_that_a_binding_holds_is_refused_before_it_is_sent(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);

        await Assert
            .That(async () => await AddInZone(session, "-03:00"))
            .Throws<TimeZoneNotFoundException>();

        await Assert.That(await session.GetAsync(new SaleKey(9))).IsNull();

        await AddInZone(session, "Etc/GMT+3");

        await Assert
            .That(Text((await session.GetAsync(new SaleKey(9)))!.Due!.Value))
            .IsEqualTo("2026-01-14");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_parameter_in_an_expression_fails_the_statement(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);

        // The first row has no zone of its own, so the parameter is read.
        await Assert
            .That(async () => await session.TimesOrOf("-03:00"))
            .Throws<DbException>()
            .WithMessageContaining("not recognized");
    }

    // The zone is in the SQL only where its filter is on, and is judged only there.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_zone_of_a_filter_that_is_off_is_not_judged(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync(
            new DayBookSessionValues { Tz = "-03:00" }
        );
        await AddAsync(session, 5, new DateTime(2026, 1, 15, 12, 0, 0), "UTC", 50);

        var ofParameter = await session.SalesOfZoneYear("-03:00", null);
        var ofSession = await session.SalesOfSessionYear(null);

        await Assert.That(ofParameter.Count).IsEqualTo(1);
        await Assert.That(ofSession.Count).IsEqualTo(1);

        await Assert
            .That(async () => await session.SalesOfZoneYear("-03:00", 2026))
            .Throws<TimeZoneNotFoundException>();

        await Assert
            .That(async () => await session.SalesOfSessionYear(2026))
            .Throws<TimeZoneNotFoundException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_column_that_is_no_name_fails_the_statement(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);
        await AddAsync(session, 5, new DateTime(2026, 1, 15, 12, 0, 0), "UTC", 50);
        var taken = new List<string>();

        // An unknown name of the shape of one is for the database to refuse, and '<-03>3' is POSIX.
        foreach (var zone in NoNames.Append("America/Nowhere").Append("<-03>3"))
        {
            await session.SetZone(5, zone);

            try
            {
                await session.WallTimes("UTC");
                taken.Add($"'{zone}' was taken");
            }
            catch (DbException error) when (error.Message.Contains("not recognized"))
            {
                // On PostgreSQL the '<' is that of the guard: the text did not have the shape of a name, and the
                // server was not asked whether it knows it.
                if (
                    provider == "postgres"
                    && zone is not ("America/Nowhere" or "<-03>3")
                    && !error.Message.Contains("\"<")
                )
                {
                    taken.Add($"'{zone}' passed the guard: {error.Message}");
                }
            }
        }

        await Assert.That(string.Join('\n', taken)).IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments("UTC", "12:00")]
    [Arguments("Etc/GMT+3", "09:00")]
    [Arguments("America/Sao_Paulo", "09:00")]
    [Arguments("America/Port-au-Prince", "07:00")]
    [Arguments("America/Argentina/Buenos_Aires", "09:00")]
    public async Task A_name_of_IANA_is_read_of_a_parameter_and_of_a_column(
        string zone,
        string time
    )
    {
        var expected = $"2026-01-15T{time}:00.0000000";

        await AssertSameOnBoth(
            async session =>
            {
                await AddAsync(session, 5, new DateTime(2026, 1, 15, 12, 0, 0), zone, 50);
                var read = (await session.WallTimes(zone)).Single(x => x.Id == 5);

                return [Text(read.Given), Text(read.Own)];
            },
            expected,
            expected
        );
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

    private static async Task AddInZone(ISession session, string zone) =>
        await session.AddSaleInZone(
            9,
            zone,
            new DateTime(2026, 1, 15, 2, 0, 0, DateTimeKind.Utc),
            new DateTime(2000, 1, 1),
            new DateOnly(2000, 1, 1)
        );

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
