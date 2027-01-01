using System.Data.Common;
using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Stays;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 117: a date with a number of days, and the days between two dates, are the same on both databases. Past the
/// ends of the calendar of C#, PostgreSQL goes on and SQLite refuses the statement.
/// </summary>
public sealed class DateDaysConformanceTests
{
    // 20,000 stays, so that the planner has a reason to choose.
    private const string ManyStays = """
        INSERT INTO "stays"."stay" ("id", "first_day", "last_day", "few", "starts")
        SELECT n, DATE '2000-01-01' + n, DATE '2000-01-01' + n + n % 9, 0, TIMESTAMPTZ '2000-01-01 00:00:00Z' + n * INTERVAL '1 day'
        FROM generate_series(1, 20000) n;
        ANALYZE "stays"."stay";

        """;

    private const string Loans = """
        module app

        create module app

        create entity Loan { id: Int @primary; taken: Date; due: Date?; days: Int? }
        """;

    private const string LoanDays = """
        module app

        insert Loan l { l.id = 1; l.taken = "2026-02-27" }
        update Loan l where l.due is null set { l.due = l.taken + 7 }
        update Loan l where l.taken == "2026-02-27" set { l.days = l.due - l.taken; l.taken -= 1 }
        """;

    private static readonly string[] Zones = ["UTC", "Pacific/Kiritimati"];
    private static readonly DateOnly First = DateOnly.MinValue;
    private static readonly DateOnly Last = DateOnly.MaxValue;
    private static readonly DateTime Noon = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task A_day_is_moved_by_a_number_of_days() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddStay(1, Day("2026-01-01"), null, 0, Noon);
                var read = new List<string>();

                var cases = new (DateOnly? Day, int? Number)[]
                {
                    (Day("2028-02-28"), 1),
                    (Day("2027-02-28"), 1),
                    (Day("2026-01-01"), -1),
                    (Day("2026-01-01"), 0),
                    (Day("2026-01-01"), 700_000),
                    (First.AddDays(2), 1),
                    (Last.AddDays(-2), 1),
                    (Last, 5),
                    (Last, -5),
                    (First, 5),
                    (Last, int.MaxValue),
                    (null, 1),
                    (Day("2026-01-01"), null),
                };

                foreach (var (day, number) in cases)
                {
                    var x = (await session.Computed(day, number, null)).Single();
                    read.Add($"{Text(x.Later)} {Text(x.Earlier)} -");
                }

                return read;
            },
            "2028-02-29 2028-02-27 -",
            "2027-03-01 2027-02-27 -",
            "2025-12-31 2026-01-02 -",
            "2026-01-01 2026-01-01 -",
            "3942-07-16 0109-06-20 -",
            "0001-01-04 0001-01-02 -",
            "9999-12-30 9999-12-28 -",
            "9999-12-31 9999-12-31 -",
            "9999-12-31 9999-12-31 -",
            "0001-01-01 0001-01-01 -",
            "9999-12-31 9999-12-31 -",
            "- - -",
            "- - -"
        );

    [Test]
    public async Task The_days_between_are_counted_both_ways() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddStay(1, Day("2026-01-01"), null, 0, Noon);
                var read = new List<string>();

                var cases = new (DateOnly? Last, DateOnly? First)[]
                {
                    (Day("2026-03-01"), Day("2026-02-01")),
                    (Day("2026-02-01"), Day("2026-03-01")),
                    (Day("2026-02-01"), Day("2026-02-01")),
                    (Last.AddDays(-1), First.AddDays(1)),
                    (null, Day("2026-02-01")),
                    (Day("2026-02-01"), null),
                };

                foreach (var (last, first) in cases)
                {
                    read.Add($"{(await session.Computed(last, 0, first)).Single().Between}");
                }

                return read;
            },
            "28",
            "-28",
            "0",
            "3652056",
            "",
            ""
        );

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_day_that_no_database_has_fails_the_statement(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddStay(1, Day("2026-01-01"), null, 0, Noon);

        var moved = new (DateOnly Day, int Number)[]
        {
            (Day("2026-01-01"), int.MaxValue),
            (Day("2026-01-01"), int.MinValue),
        };

        foreach (var (day, number) in moved)
        {
            // A condition too, which reads no such day.
            await Assert
                .That(async () => await session.AfterDay(day, number))
                .Throws<DbException>()
                .WithMessageContaining("date out of range");

            await Assert
                .That(async () => await session.AddStayOf(2, day, number, Noon))
                .Throws<DbException>()
                .WithMessageContaining("date out of range");
        }

        var between = new (DateOnly Last, DateOnly First)[]
        {
            (Last, Day("2026-01-01")),
            (Day("2026-01-01"), First),
            (Last, Last),
        };

        foreach (var (last, first) in between)
        {
            await Assert
                .That(async () => await session.Computed(last, 0, first))
                .Throws<DbException>()
                .WithMessageContaining("cannot subtract infinite dates");
        }

        await Assert.That((await session.OfRows(1)).Count).IsEqualTo(1);
    }

    [Test]
    public async Task On_PostgreSql_a_filter_goes_on_past_the_ends_of_the_calendar()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddStay(1, First, null, 0, Noon);
        await session.AddStay(2, First.AddDays(1), null, 0, Noon);
        await session.AddStay(3, Last.AddDays(-1), null, 0, Noon);
        await session.AddStay(4, Last, null, 0, Noon);

        var cases = new (DateOnly Day, int Number, string Found)[]
        {
            (Last.AddDays(-1), 1, "4"),
            (Last.AddDays(-1), 2, "4"),
            (First.AddDays(1), -1, "2 3 4"),
            (First.AddDays(1), -2, "2 3 4"),
        };

        foreach (var (day, number, found) in cases)
        {
            var stays = await session.AfterDay(day, number);

            await Assert.That(Ids(stays.Select(x => x.Id))).IsEqualTo(found);
        }
    }

    [Test]
    public async Task On_PostgreSql_a_day_that_CSharp_does_not_have_fails_where_it_is_read()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddStay(1, Day("2026-01-01"), null, 0, Noon);

        var last = (await session.Computed(Last.AddDays(-1), 1, null)).Single();
        var first = (await session.Computed(First.AddDays(1), -1, null)).Single();

        await Assert.That(last.Later).IsEqualTo(Last);
        await Assert.That(first.Later).IsEqualTo(First);

        foreach (var (day, number) in new[] { (Last.AddDays(-1), 2), (First.AddDays(1), -2) })
        {
            await Assert
                .That(async () => await session.Computed(day, number, null))
                .Throws<ArgumentOutOfRangeException>();
        }
    }

    [Test]
    public async Task On_PostgreSql_a_day_past_the_ends_of_the_calendar_is_stored_as_it_is()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddStayOf(1, Last.AddDays(-1), 1, Noon);
        await session.AddStayOf(2, Last.AddDays(-1), 2, Noon);

        var stored = await harness.RowsAsync(
            """SELECT "last_day"::text || ' ' || ("last_day" = 'infinity') FROM "stays"."stay" ORDER BY "id" """
        );

        await Assert
            .That(string.Join(", ", stored))
            .IsEqualTo("9999-12-31 false, 10000-01-01 false");
        await Assert.That(Ids((await session.OfNights(2)).Select(x => x.Id))).IsEqualTo("2");
    }

    [Test]
    public async Task On_SQLite_a_day_past_the_ends_of_the_calendar_fails_the_statement()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddStay(1, Day("2026-01-01"), null, 0, Noon);

        var moved = new (DateOnly Day, int Number)[]
        {
            (Last.AddDays(-1), 1),
            (Last.AddDays(-1), 2),
            (First.AddDays(1), -1),
            (First.AddDays(1), -2),
        };

        foreach (var (day, number) in moved)
        {
            // A condition too, which reads no such day.
            await Assert
                .That(async () => await session.AfterDay(day, number))
                .Throws<DbException>()
                .WithMessageContaining("date out of range");

            await Assert
                .That(async () => await session.AddStayOf(2, day, number, Noon))
                .Throws<DbException>()
                .WithMessageContaining("date out of range");
        }
    }

    [Test]
    public async Task It_is_computed_in_every_clause() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddStay(1, Day("2026-03-01"), Day("2026-03-04"), 2, Noon);
                await session.AddStay(2, Day("2026-02-28"), null, -1, Noon.AddDays(1));
                await session.AddStay(3, Day("2026-03-01"), Day("2026-03-02"), 0, Noon.AddDays(2));
                var read = new List<string>();

                foreach (var x in await session.OfRows(3))
                {
                    read.Add(
                        $"{x.Id} {Text(x.Freed)} {x.Nights} {Text(x.Before)} {Text(x.Shifted)} {Text(x.Grouped)} "
                            + $"{Text(x.Chained)} {x.Week} {x.Since} {x.Own} {Text(x.OwnFreed)} {Text(x.Called)} {x.CalledNights}"
                    );
                }

                read.AddRange((await session.ByNextDay()).Select(x => $"{Text(x.Day)} {x.Many}"));
                read.Add(Ids((await session.AfterDay(Day("2026-02-28"), 1)).Select(x => x.Id)));
                read.Add(Ids((await session.AfterDay(Day("2026-02-28"))).Select(x => x.Id)));

                read.Add(
                    Ids((await session.FromNextDay(Day("2026-02-28"))).Select(x => x.Id).Order())
                );

                read.Add(Ids((await session.OfNights(3)).Select(x => x.Id)));

                foreach (var zone in Zones)
                {
                    var day = Day("2026-03-01");

                    read.Add(Ids((await session.StartingNextDay(day, zone)).Select(x => x.Id)));
                    read.Add(Ids((await session.WithinDay(day, zone)).Select(x => x.Id)));
                }

                return read;
            },
            "2 -  2026-03-01 2026-03-04 2026-02-26 2026-03-02  58  - 2026-03-01 ",
            "1 2026-03-05 3 2026-02-27 2026-03-05 2026-02-27 2026-03-03 28 59 3 2026-03-05 2026-03-02 3",
            "3 2026-03-03 1 2026-03-01 2026-03-05 2026-02-27 2026-03-03 14 59 1 2026-03-03 2026-03-02 1",
            "2026-03-01 1",
            "2026-03-02 2",
            "1 3",
            "1 2 3",
            "1 3",
            "1",
            "2",
            "1",
            "1",
            ""
        );

    [Test]
    public async Task A_view_and_a_data_statement_of_a_migration_compute_it()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddStay(1, Day("2026-03-01"), Day("2026-03-04"), 2, Noon);
                await session.AddStay(2, Day("2026-02-28"), null, 0, Noon);

                return [.. (await session.StayEnds()).Select(x => $"{Text(x.Freed)} {x.Nights}")];
            },
            "2026-03-05 3",
            "- "
        );

        await using var postgres = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(
            postgres.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory(Loans, LoanDays));

        await using var sqlite = SqliteAppliedDatabase.Create();
        var onSqlite = await sqlite.ApplyAsync(Loans, LoanDays);
        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(onSqlite.Refusal?.Message).IsNull();

        const string Row = "2026-02-26 2026-03-06 7";

        var onPostgres = await postgres.RowsAsync(
            "SELECT taken::text || ' ' || due::text || ' ' || days::text FROM app.loan"
        );

        var ofSqlite = await sqlite.RowsAsync(
            "SELECT taken || ' ' || due || ' ' || days FROM \"app.loan\""
        );

        await Assert.That(string.Join('\n', onPostgres)).IsEqualTo(Row);
        await Assert.That(string.Join('\n', ofSqlite)).IsEqualTo(Row);
    }

    [Test]
    public async Task A_mutation_moves_the_day_of_a_row() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddStayOf(1, Day("2026-02-27"), 3, Noon);
                await session.Move(1, 10);
                await session.MoveBack(1, 4);
                var x = (await session.OfRows(0)).Single();

                return [$"{Text(x.Grouped)} {Text(x.Freed)} {x.Nights}"];
            },
            "2026-03-07 2026-03-13 6"
        );

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_check_counts_the_days(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var day = Day("2026-02-01");
        await session.AddLease(1, day, day.AddDays(1));
        await session.AddLease(2, day, day.AddDays(30));

        foreach (var last in new[] { day, day.AddDays(-1), day.AddDays(31) })
        {
            await Assert
                .That(async () => await session.AddLease(3, day, last))
                .Throws<DbException>()
                .WithMessageContaining("constraint");
        }

        await Assert
            .That(async () => await session.AddLease(3, day, Last))
            .Throws<DbException>()
            .WithMessageContaining("cannot subtract infinite dates");
    }

    [Test]
    public async Task On_PostgreSql_the_day_of_a_condition_is_sought_by_the_index()
    {
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await using var factory = GoodbPostgres.CreateSessionFactory(
            harness.ConnectionString,
            log.ForPostgreSql()
        );

        await using var session = await factory.OpenSessionAsync();
        await session.FromNextDay(Day("2054-01-01"));
        var ofDay = log.Entries[^1].Sql;
        await session.StartingNextDay(Day("2026-07-01"), "UTC");
        var ofInstant = log.Entries[^1].Sql;
        await session.OfNights(3);
        var ofNights = log.Entries[^1].Sql;

        // What each parameter is, by what the SQL does with it, and a value of it.
        static async Task<string> PlanOf(ProviderHarness harness, string rows, string sql)
        {
            var given = Enumerable
                .Range(1, 9)
                .Select(x => $"${x}")
                .Where(x => sql.Contains(x, StringComparison.Ordinal))
                .Select(x =>
                    sql.Contains($"CAST({x} AS date)", StringComparison.Ordinal)
                        ? (Type: "date", Value: "'2054-01-01'")
                    : sql.Contains($"AT TIME ZONE {x}", StringComparison.Ordinal)
                        ? (Type: "text", Value: "'UTC'")
                    : (Type: "integer", Value: "1")
                )
                .ToList();

            var plan = await harness.RowsAsync(
                $"{rows}SET plan_cache_mode = force_generic_plan; "
                    + $"PREPARE asked({string.Join(", ", given.Select(x => x.Type))}) AS {sql}; "
                    + $"EXPLAIN EXECUTE asked({string.Join(", ", given.Select(x => x.Value))})"
            );

            return string.Join('\n', plan);
        }

        var plans = await PlanOf(harness, ManyStays, ofDay);
        var ofInstants = await PlanOf(harness, string.Empty, ofInstant);
        var ofComputed = await PlanOf(harness, string.Empty, ofNights);

        await Assert.That(plans).Matches(@"Index Cond: .*first_day >= ");
        await Assert.That(ofInstants).Matches(@"Index Cond: .*starts >= ");
        await Assert.That(ofComputed).Matches(@"Index Cond: .*last_day - ");
    }

    [Test]
    public async Task On_SQLite_the_day_of_a_condition_is_sought_by_the_index()
    {
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await using var factory = GoodbSqlite.CreateSessionFactory(
            harness.ConnectionString,
            log.ForSqlite()
        );

        await using var session = await factory.OpenSessionAsync();
        await session.FromNextDay(Day("2026-07-01"));
        var ofDay = log.Entries[^1].Sql;
        await session.StartingNextDay(Day("2026-07-01"), "UTC");
        var ofInstant = log.Entries[^1].Sql;
        await session.OfNights(3);
        var ofNights = log.Entries[^1].Sql;

        async Task<string> PlanOf(string sql) =>
            await SqlitePlanAsync(harness.ConnectionString, sql);

        await Assert.That(await PlanOf(ofDay)).Matches(@"SEARCH .*first_day_idx \(first_day>\?\)");

        await Assert
            .That(await PlanOf(ofInstant))
            .Matches(@"SEARCH .*starts_idx \(starts>\? AND starts<\?\)");

        await Assert.That(await PlanOf(ofNights)).Matches(@"SEARCH .*nights_idx \(<expr>=\?\)");
    }

    // A connection of its own has none of the functions of the provider, which a plan only looks for.
    private static async Task<string> SqlitePlanAsync(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();

        connection.CreateFunction(
            "goodb_add_days",
            static (string? day, long? _) => day,
            isDeterministic: true
        );

        connection.CreateFunction(
            "goodb_days_between",
            static (string? _, string? _) => (long?)0,
            isDeterministic: true
        );

        connection.CreateFunction(
            "goodb_in_zone",
            static (string? instant, string? _) => instant,
            isDeterministic: true
        );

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
            await using var session = await harness.Factory.OpenSessionAsync();

            return await scenario(session);
        });

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    private static string Ids(IEnumerable<int> ids) => string.Join(' ', ids);

    private static DateOnly Day(string text) => DateOnly.Parse(text, CultureInfo.InvariantCulture);

    private static string Text(DateOnly? day) =>
        day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-";
}
