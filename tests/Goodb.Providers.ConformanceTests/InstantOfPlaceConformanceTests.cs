using System.Data.Common;
using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Passes;
using Goodb.SourceGeneration.Expressions;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 109: both databases give the same instant for a date and a time of a place, also where the clocks skip that time
/// or show it twice, and a filter by it is served by the index of the instant that is stored.
/// </summary>
public sealed class InstantOfPlaceConformanceTests
{
    private const string NewYork = "America/New_York";
    private const string SaoPaulo = "America/Sao_Paulo";

    // 20,000 passes of 100 tenants, so that the planner has a reason to choose.
    private const string ManyPasses = """
        INSERT INTO "passes"."tenant" ("id", "tz") SELECT n, 'America/Sao_Paulo' FROM generate_series(1, 100) n;
        INSERT INTO "passes"."pass" ("id", "tenant_id", "until")
        SELECT n, 1 + n % 100, TIMESTAMPTZ '2020-01-01 00:00:00Z' + n * INTERVAL '200 minutes' FROM generate_series(1, 20000) n;
        ANALYZE "passes"."tenant"; ANALYZE "passes"."pass";

        """;

    private const string Visits = """
        module app

        create module app

        create entity Visit { id: Int @primary; local: LocalDateTime; zone: String; at: DateTime? }
        """;

    private const string VisitInstants = """
        module app

        insert Visit v { v.id = 1; v.local = "2026-03-08T02:30"; v.zone = "America/New_York" }
        insert Visit v { v.id = 2; v.local = "2000-01-01T00:00"; v.zone = "America/Sao_Paulo" }
        update Visit v where v.id == 1 set { v.at = datetime(v.local.date, v.local.time, v.zone) }
        update Visit v where v.at is null set { v.at = datetime("2026-07-01", "00:00", "America/Sao_Paulo") }
        """;

    private static readonly string[] EdgeZones = ["Etc/GMT+12", "UTC", "Etc/GMT-14"];

    // What the specification found on PostgreSQL, by the day, the time, the zone and the instant.
    private static readonly (string Day, string Time, string Zone, string Instant)[] Table =
    [
        ("2026-03-08", "02:30", NewYork, "2026-03-08T07:30:00Z"),
        ("2026-11-01", "01:30", NewYork, "2026-11-01T06:30:00Z"),
        ("2018-11-04", "00:00", SaoPaulo, "2018-11-04T03:00:00Z"),
        ("2018-02-17", "23:30", SaoPaulo, "2018-02-18T02:30:00Z"),
        ("2026-10-25", "00:00", "Atlantic/Azores", "2026-10-25T01:00:00Z"),
        ("2026-10-04", "02:30", "Australia/Sydney", "2026-10-03T16:30:00Z"),
        ("2026-04-05", "02:30", "Australia/Sydney", "2026-04-04T16:30:00Z"),
        ("2027-03-28", "01:30", "Europe/Dublin", "2027-03-28T01:30:00Z"),
        ("2026-07-01", "12:00", "Asia/Kolkata", "2026-07-01T06:30:00Z"),
        ("2011-12-30", "12:00", "Pacific/Apia", "2011-12-30T22:00:00Z"),
        ("2026-07-01", "00:00", "Etc/GMT+3", "2026-07-01T03:00:00Z"),
    ];

    [Test]
    public async Task The_zone_is_a_parameter_or_a_column() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddProbes([
                    .. Table.Select(
                        (x, i) => new NewProbe(i, Date(x.Day), Time(x.Time), x.Zone, Utc(2026))
                    ),
                ]);

                var given = new List<string>();

                foreach (var (day, time, zone, _) in Table)
                {
                    given.Add(Text((await session.InstantOf(Date(day), Time(time), zone)).At));
                }

                return
                [
                    .. given,
                    .. (await session.InstantsOfRows()).Select(x => Text(x.At)),
                    .. (await session.InstantsOfView()).Select(x => Text(x.At)),
                ];
            },
            [
                .. Table.Select(x => x.Instant),
                .. Table.Select(x => x.Instant),
                .. Table.Select(x => x.Instant),
            ]
        );

    [Test]
    public async Task Each_argument_is_a_literal() =>
        await AssertSameOnBoth(
            async session =>
            {
                var x = await session.InstantsOfLiterals();

                return
                [
                    Text(x.Skipped),
                    Text(x.Twice),
                    Text(x.Midnight),
                    $"{x.First.Ticks}",
                    Text(x.Last),
                ];
            },
            "2026-03-08T07:30:00Z",
            "2026-11-01T06:30:00Z",
            "2026-10-25T01:00:00Z",
            "0",
            "9999-12-31T23:59:59.999999Z"
        );

    [Test]
    public async Task What_is_computed_is_an_argument_too() =>
        await AssertSameOnBoth(
            async session =>
            {
                var near = new DateTime(2026, 11, 1, 5, 30, 0, DateTimeKind.Utc);

                await session.AddProbes([
                    new NewProbe(1, Date("2026-07-01"), Time("10:00"), null, near),
                    new NewProbe(2, Date("2026-07-01"), null, "Asia/Tokyo", near.AddHours(3)),
                ]);

                var one = (await session.Computed(1, null, true, NewYork)).Single();

                var other = (
                    await session.Computed(2, Date("2026-01-01"), false, NewYork)
                ).Single();

                // The first pass of an hour that happens twice comes back an hour later.
                return
                [
                    $"{Text(one.At)} {Text(one.Home)} {Text(one.Again)}",
                    $"{Text(other.At)} {Text(other.Home)} {Text(other.Again)}",
                ];
            },
            "2026-07-01T22:00:00.25Z 2026-07-01T13:00:00Z 2026-11-01T06:30:00Z",
            "2025-12-31T21:00:00Z - 2026-11-01T08:30:00Z"
        );

    [Test]
    public async Task A_missing_argument_gives_a_missing_instant() =>
        await AssertSameOnBoth(
            async session =>
            {
                var (day, time) = (Date("2026-07-01"), Time("10:00"));

                await session.AddProbes([
                    new NewProbe(1, null, time, NewYork, Utc(2026)),
                    new NewProbe(2, day, null, NewYork, Utc(2026)),
                    new NewProbe(3, day, time, null, Utc(2026)),
                    new NewProbe(4, day, time, NewYork, Utc(2026)),
                ]);

                return
                [
                    .. (await session.InstantsOfRows()).Select(x => Text(x.At)),
                    Text((await session.InstantsOfSome(null, time, NewYork)).At),
                    Text((await session.InstantsOfSome(day, null, NewYork)).At),
                    Text((await session.InstantsOfSome(day, time, null)).At),
                    Text((await session.InstantsOfSome(day, time, NewYork)).At),
                ];
            },
            "-",
            "-",
            "-",
            "2026-07-01T14:00:00Z",
            "-",
            "-",
            "-",
            "2026-07-01T14:00:00Z"
        );

    // At every time and in every zone, and the days beside them are instants of their own.
    [Test]
    public async Task The_ends_of_the_calendar_are_those_of_the_instants() =>
        await AssertSameOnBoth(
            async session =>
            {
                var read = new List<string>();
                var late = new TimeOnly(23, 59, 59, 999, 999);

                foreach (var zone in EdgeZones)
                {
                    foreach (var time in new[] { TimeOnly.MinValue, late })
                    {
                        foreach (
                            var day in new[]
                            {
                                DateOnly.MinValue,
                                DateOnly.MinValue.AddDays(1),
                                DateOnly.MaxValue.AddDays(-1),
                                DateOnly.MaxValue,
                            }
                        )
                        {
                            read.Add(Text((await session.InstantOf(day, time, zone)).At));
                        }
                    }
                }

                return [string.Join('\n', read)];
            },
            """
            0001-01-01T00:00:00Z
            0001-01-02T12:00:00Z
            9999-12-30T12:00:00Z
            9999-12-31T23:59:59.999999Z
            0001-01-01T00:00:00Z
            0001-01-03T11:59:59.999999Z
            9999-12-31T11:59:59.999999Z
            9999-12-31T23:59:59.999999Z
            0001-01-01T00:00:00Z
            0001-01-02T00:00:00Z
            9999-12-30T00:00:00Z
            9999-12-31T23:59:59.999999Z
            0001-01-01T00:00:00Z
            0001-01-02T23:59:59.999999Z
            9999-12-30T23:59:59.999999Z
            9999-12-31T23:59:59.999999Z
            0001-01-01T00:00:00Z
            0001-01-01T10:00:00Z
            9999-12-29T10:00:00Z
            9999-12-31T23:59:59.999999Z
            0001-01-01T00:00:00Z
            0001-01-02T09:59:59.999999Z
            9999-12-30T09:59:59.999999Z
            9999-12-31T23:59:59.999999Z
            """
        );

    [Test]
    public async Task A_filter_by_the_ends_of_the_calendar_keeps_what_is_between() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddTenant(1, SaoPaulo);

                await session.AddPass(
                    1,
                    1,
                    DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc)
                );

                await session.AddPass(2, 1, Utc(2026));

                await session.AddPass(
                    3,
                    1,
                    DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc)
                );

                return
                [
                    Ids((await session.StillValid(1, DateOnly.MinValue)).Select(x => x.Id)),
                    Ids((await session.StillValid(1, DateOnly.MaxValue)).Select(x => x.Id)),
                    Ids((await session.ValidIn(1, DateOnly.MinValue, NewYork)).Select(x => x.Id)),
                    Ids((await session.ValidIn(1, DateOnly.MaxValue, NewYork)).Select(x => x.Id)),
                ];
            },
            "2 3",
            "",
            "2 3",
            ""
        );

    // An end that is exclusive: a pass that ends at the midnight of the day is of the day before.
    [Test]
    public async Task A_filter_by_the_start_of_a_day_of_a_place() =>
        await AssertSameOnBoth(
            async session =>
            {
                var midnight = new DateTime(2018, 11, 4, 3, 0, 0, DateTimeKind.Utc);
                var day = new DateOnly(2018, 11, 4);

                await session.AddTenant(1, SaoPaulo);
                await session.AddTenant(2, null);
                await session.AddPass(1, 1, midnight.AddTicks(-10));
                await session.AddPass(2, 1, midnight);
                await session.AddPass(3, 1, midnight.AddTicks(10));
                await session.AddPass(4, 2, midnight.AddYears(1));
                await session.AddPass(5, 1, null);

                return
                [
                    Ids((await session.StillValid(1, day)).Select(x => x.Id)),
                    Ids((await session.StillValid(2, day)).Select(x => x.Id)),
                    Ids((await session.ValidIn(1, day, SaoPaulo)).Select(x => x.Id)),
                    Ids((await session.ValidByFunction(day)).Select(x => x.Id)),
                    Ids((await session.ValidIf(day, SaoPaulo)).Select(x => x.Id)),
                    // A filter that is off asks nothing of the zone.
                    Ids((await session.ValidIf(null, "-03:00")).Select(x => x.Id)),
                ];
            },
            "3",
            "",
            "3",
            "3",
            "3 4",
            "1 2 3 4 5"
        );

    [Test]
    public async Task A_group_has_an_instant_as_its_key() =>
        await AssertSameOnBoth(
            async session =>
            {
                var day = Date("2026-07-01");

                await session.AddProbes([
                    new NewProbe(1, day, null, null, Utc(2026)),
                    new NewProbe(2, day, null, null, Utc(2026)),
                    new NewProbe(3, day.AddDays(1), null, null, Utc(2026)),
                ]);

                return
                [
                    .. (await session.ByInstant(NewYork)).Select(x => $"{Text(x.At)} {x.Many}"),
                ];
            },
            "2026-07-01T04:00:00Z 2",
            "2026-07-02T04:00:00Z 1"
        );

    [Test]
    public async Task A_mutation_filters_by_it_and_writes_it() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddTenant(1, NewYork);
                await session.AddUntil(1, 1, Date("2026-07-01"), NewYork);
                await session.AddUntil(2, 1, Date("2026-07-03"), NewYork);
                await session.Renew(1, Date("2026-07-02"), Time("18:30"), "Asia/Tokyo");
                var renewed = await Passes(session);
                await session.DropBefore(Date("2026-07-03"), NewYork);

                return [renewed, await Passes(session)];
            },
            "1 2026-07-02T09:30:00Z, 2 2026-07-03T04:00:00Z",
            ""
        );

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_offset_in_a_parameter_is_refused_before_anything_is_sent(string provider)
    {
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var factory = Logged(provider, harness, log);

        await using var session = await factory.OpenSessionAsync(
            new PassesSessionValues { Home = "-03:00" }
        );

        log.Clear();
        var day = Date("2026-07-01");

        Func<Task>[] calls =
        [
            async () => await session.InstantOf(day, TimeOnly.MinValue, "-03:00"),
            async () => await session.ValidIn(1, day, "-03:00"),
            async () => await session.ValidIf(day, "-03:00"),
            async () => await session.AddUntil(1, 1, day, "-03:00"),
            async () => await session.DropBefore(day, "-03:00"),
            async () => await session.Computed(1, day, true, NewYork),
        ];

        foreach (var call in calls)
        {
            await Assert.That(call).Throws<TimeZoneNotFoundException>();
        }

        await Assert.That(log.Entries.Where(x => x.Sql.Length > 0)).IsEmpty();
    }

    [Test]
    [Arguments("postgres", "-03:00")]
    [Arguments("sqlite", "-03:00")]
    [Arguments("postgres", "EST")]
    [Arguments("sqlite", "EST")]
    [Arguments("postgres", "America/Nowhere")]
    [Arguments("sqlite", "America/Nowhere")]
    public async Task A_column_that_is_no_name_fails_the_statement(string provider, string zone)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);
        var day = Date("2026-07-01");
        await session.AddTenant(1, zone);
        await session.AddPass(1, 1, Utc(2027));
        await session.AddProbes([new NewProbe(1, day, TimeOnly.MinValue, zone, Utc(2026))]);

        Func<Task>[] calls =
        [
            async () => await session.InstantsOfRows(),
            async () => await session.InstantsOfView(),
            async () => await session.StillValid(1, day),
            async () => await session.Renew(1, day.AddYears(5), TimeOnly.MinValue, NewYork),
        ];

        foreach (var call in calls)
        {
            await Assert.That(call).Throws<DbException>().WithMessageContaining("not recognized");
        }

        await Assert.That(await Passes(session)).IsEqualTo("1 2027-01-01T00:00:00Z");
    }

    // Each change of each zone, where the offsets of PostgreSQL and of the machine are the same around it.
    [Test]
    public async Task Both_give_the_same_around_each_change_of_each_zone()
    {
        var probes = TimeZoneNames
            .All.Order(StringComparer.Ordinal)
            .Where(x => TimeZoneInfo.TryFindSystemTimeZoneById(x, out _))
            .SelectMany(AroundChanges)
            .Select((x, i) => x with { Id = i })
            .ToList();

        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await OpenAsync(harness);

            foreach (var some in probes.Chunk(5_000))
            {
                await session.AddProbes([.. some]);
            }

            return
            [
                .. (await session.InstantsOfRows()).Select(x =>
                    $"{x.Shown!.Value.Ticks} {x.At!.Value.Ticks}"
                ),
            ];
        });

        // The rules of a zone are others where the two do not even show the same time at an instant.
        var others = probes
            .Where(x => Shown(postgres[x.Id]) != Shown(sqlite[x.Id]))
            .Select(x => x.Zone!)
            .ToHashSet();

        var compared = probes.Where(x => !others.Contains(x.Zone!)).ToList();

        var differences = compared
            .Where(x => postgres[x.Id] != sqlite[x.Id])
            .Select(x => $"{x.Zone} {x.Day:O} {x.Time:O}: {postgres[x.Id]} | {sqlite[x.Id]}");

        await Assert.That(string.Join('\n', differences.Take(20))).IsEqualTo(string.Empty);
        await Assert.That(others.Count).IsLessThan(40);
        await Assert.That(compared.Count).IsGreaterThan(50_000);
    }

    // A plan that serves every value, which is what a statement that is prepared comes to.
    [Test]
    public async Task On_PostgreSql_a_generic_plan_reads_by_the_index()
    {
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var factory = Logged("postgres", harness, log);
        await using var session = await OpenAsync(factory);
        await session.StillValid(1, Date("2026-07-01"));
        var ofColumn = log.Entries[^1].Sql;
        await session.ValidIn(1, Date("2026-07-01"), SaoPaulo);
        var ofParameter = log.Entries[^1].Sql;

        // What a parameter is, by the name that the SQL gives it.
        string Typed(string name) =>
            ofParameter.Contains($"AT TIME ZONE {name}", StringComparison.Ordinal) ? "text"
            : ofParameter.Contains($"CAST({name} AS date)", StringComparison.Ordinal) ? "date"
            : "integer";

        string Valued(string type) =>
            type switch
            {
                "text" => $"'{SaoPaulo}'",
                "date" => "'2026-07-01'",
                _ => "1",
            };

        string[] types = [Typed("$1"), Typed("$2"), Typed("$3")];

        var plan = string.Join(
            '\n',
            await harness.RowsAsync(
                ManyPasses
                    + "SET plan_cache_mode = force_generic_plan; "
                    + $"PREPARE still_valid(integer, date) AS {ofColumn}; "
                    + "EXPLAIN EXECUTE still_valid(1, '2026-07-01')"
            )
        );

        await Assert.That(plan).Matches(@"Index Cond: .*until > \(\(\$2 \+ '00:00:00'::time");

        var other = string.Join(
            '\n',
            await harness.RowsAsync(
                "SET plan_cache_mode = force_generic_plan; "
                    + $"PREPARE valid_in({string.Join(", ", types)}) AS {ofParameter}; "
                    + $"EXPLAIN EXECUTE valid_in({string.Join(", ", types.Select(Valued))})"
            )
        );

        await Assert.That(other).Matches(@"Index Cond: .*until > \(\(\$\d \+ '00:00:00'::time");
    }

    [Test]
    public async Task On_SQLite_the_filter_reads_by_the_index()
    {
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var factory = Logged("sqlite", harness, log);
        await using var session = await OpenAsync(factory);
        await session.StillValid(1, Date("2026-07-01"));
        var ofColumn = log.Entries[^1].Sql;
        await session.ValidIn(1, Date("2026-07-01"), SaoPaulo);
        var ofParameter = log.Entries[^1].Sql;

        foreach (var sql in new[] { ofColumn, ofParameter })
        {
            await Assert
                .That(await SqlitePlanAsync(harness.ConnectionString, sql))
                .Matches(@"SEARCH p USING .*tenant_id_until_idx \(tenant_id=\? AND until>\?\)");
        }
    }

    [Test]
    public async Task A_data_statement_fills_an_instant_on_both()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();

        var onPostgres = await new MigrationApplier(
            postgres.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory(Visits, VisitInstants));

        await using var sqlite = SqliteAppliedDatabase.Create();
        var onSqlite = await sqlite.ApplyAsync(Visits, VisitInstants);

        await Assert.That(onPostgres.Refusal?.Message).IsNull();
        await Assert.That(onSqlite.Refusal?.Message).IsNull();

        await Assert
            .That(
                string.Join(
                    '\n',
                    await postgres.RowsAsync(
                        "SELECT (at AT TIME ZONE 'UTC')::text FROM app.visit ORDER BY id"
                    )
                )
            )
            .IsEqualTo("2026-03-08 07:30:00\n2026-07-01 03:00:00");

        await Assert
            .That(
                string.Join(
                    '\n',
                    await sqlite.RowsAsync("SELECT at FROM \"app.visit\" ORDER BY id")
                )
            )
            .IsEqualTo("2026-03-08 07:30:00.000000\n2026-07-01 03:00:00.000000");
    }

    // The times that the clocks show on both sides of a change, and those that they skip or show twice.
    private static IEnumerable<NewProbe> AroundChanges(string name)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(name);
        var last = new DateTime(2038, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var start = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        for (var day = start; day < last; day = day.AddDays(1))
        {
            var (before, after) = (zone.GetUtcOffset(day), zone.GetUtcOffset(day.AddDays(1)));

            if (before == after)
            {
                continue;
            }

            var change = ChangeBetween(day, day.AddDays(1), zone);
            var (least, most) = before < after ? (before, after) : (after, before);

            TimeSpan[] shown =
            [
                least - TimeSpan.FromSeconds(1),
                least,
                (least + most) / 2,
                most - TimeSpan.FromTicks(10),
                most,
            ];

            for (var i = 0; i < shown.Length; i++)
            {
                var wall = change + shown[i];

                // The instants on both sides tell whether the two databases have the same rules.
                yield return new NewProbe(
                    0,
                    DateOnly.FromDateTime(wall),
                    TimeOnly.FromDateTime(wall),
                    name,
                    change.AddSeconds(i % 2 == 0 ? -1 : 0)
                );
            }
        }
    }

    private static DateTime ChangeBetween(DateTime before, DateTime after, TimeZoneInfo zone)
    {
        var offset = zone.GetUtcOffset(before);

        while (after - before > TimeSpan.FromSeconds(1))
        {
            var middle = before.AddSeconds(Math.Floor((after - before).TotalSeconds / 2));

            if (zone.GetUtcOffset(middle) == offset)
            {
                before = middle;
            }
            else
            {
                after = middle;
            }
        }

        return after;
    }

    private static string Shown(string row) => row[..row.IndexOf(' ')];

    private static ISessionFactory Logged(
        string provider,
        ProviderHarness harness,
        RecordedLog log
    ) =>
        provider == "postgres"
            ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
            : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

    // A connection of its own has none of the functions of the provider, which a plan only looks for.
    private static async Task<string> SqlitePlanAsync(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();

        connection.CreateFunction(
            "goodb_instant",
            static (string? day, string? _, string? _) => day,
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
            await using var session = await OpenAsync(harness);

            return await scenario(session);
        });

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    private static async Task<ISession> OpenAsync(ProviderHarness harness) =>
        await OpenAsync(harness.Factory);

    private static async Task<ISession> OpenAsync(ISessionFactory factory) =>
        await factory.OpenSessionAsync(new PassesSessionValues { Home = SaoPaulo });

    private static async Task<string> Passes(ISession session) =>
        string.Join(", ", (await session.AllPasses()).Select(x => $"{x.Id} {Text(x.Until)}"));

    private static string Ids(IEnumerable<int> ids) => string.Join(' ', ids);

    private static DateOnly Date(string text) => DateOnly.Parse(text, CultureInfo.InvariantCulture);

    private static TimeOnly Time(string text) => TimeOnly.Parse(text, CultureInfo.InvariantCulture);

    private static DateTime Utc(int year) => new(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static string Text(DateTime? value) =>
        value?.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFK", CultureInfo.InvariantCulture) ?? "-";
}
