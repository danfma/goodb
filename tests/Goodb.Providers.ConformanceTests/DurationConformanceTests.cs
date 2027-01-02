using System.Data.Common;
using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Leases;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 126: an instant with a number of seconds, minutes or hours is the same on both databases, to the last of its six
/// digits. Past the ends of the calendar of C#, PostgreSQL goes on and SQLite refuses the statement.
/// </summary>
public sealed class DurationConformanceTests
{
    // 20,000 leases, so that the planner has a reason to choose.
    private const string ManyLeases = """
        INSERT INTO "leases"."lease" ("id", "starts", "until", "wall", "length", "few")
        SELECT n, now() + n * INTERVAL '1 hour', now() + n * INTERVAL '1 hour', TIMESTAMP '2026-01-01' + n * INTERVAL '1 hour', n % 9, 0
        FROM generate_series(1, 20000) n;
        ANALYZE "leases"."lease";

        """;

    private const string Jobs = """
        module app

        create module app

        create entity Job {
          id: Int @primary; starts: DateTime; until: DateTime?; wait: Int
          rules { check(until > starts + seconds(wait), name: "job_waits"); index((starts + minutes(wait)), name: "job_ready") }
        }
        """;

    private const string JobEnds = """
        module app

        insert Job j { j.id = 1; j.starts = "2026-02-28T23:59:59.999999Z"; j.wait = 5 }
        update Job j where j.until is null set { j.until = j.starts + minutes(j.wait) }
        update Job j where j.id == 1 set { j.starts -= hours(1) }
        """;

    // A function of the module has the name of one of the language here.
    private const string JobRules = """
        module app

        create @pure function minutes(n: Int): Int = "abs"

        alter entity Job {
          add check(until >= starts + std.minutes(wait), name: "job_ends")
          add index((wait + minutes(wait)), name: "job_own")
          add index((starts + std.minutes(wait)), name: "job_std")
        }
        """;

    private static readonly DateTime First = DateTime.SpecifyKind(
        DateTime.MinValue,
        DateTimeKind.Utc
    );

    // To the microsecond, which is what both databases keep.
    private static readonly DateTime Last = DateTime.SpecifyKind(
        DateTime.MaxValue.AddTicks(-9),
        DateTimeKind.Utc
    );

    private static readonly DateTime Noon = At("2026-03-01 12:00:00.000000");

    private static readonly string[] Instants =
    [
        "2026-03-01 12:00:00.000000",
        "2026-03-01 12:00:00.000001",
        "2026-03-01 12:00:00.999999",
        "2026-03-01 23:59:59.999999",
        "2026-12-31 23:59:59.000001",
        "2027-01-01 00:00:00.000000",
        "2027-02-28 23:59:59.999999",
        "2028-02-28 23:59:59.999999",
        "2028-02-29 00:00:00.000001",
        "1969-12-31 23:59:59.999999",
        "1970-01-01 00:00:00.000001",
        "1900-02-28 23:59:59.000001",
        "0001-01-09 00:00:00.000001",
        "9999-12-23 23:59:59.999998",
    ];

    private static readonly int[] Counts = [0, 1, -1, 59, 86_400 / 3600, -100];

    [Test]
    public async Task An_instant_is_moved_as_CSharp_moves_it_to_the_last_digit()
    {
        var cases = Instants.SelectMany(x => Counts.Select(y => (At: At(x), Count: y))).ToList();

        await AssertSameOnBoth(
            async session =>
            {
                await Add(session, 1, Noon);
                var read = new List<string>();

                foreach (var (at, count) in cases)
                {
                    var x = (await session.Moved(at, Wall(at), count)).Single();

                    await Assert.That(x.S!.Value.Kind).IsEqualTo(DateTimeKind.Utc);

                    read.Add(
                        $"{Text(x.S)} {Text(x.M)} {Text(x.H)} {Text(x.WallS)} {Text(x.WallH)}"
                    );
                }

                return read;
            },
            [
                .. cases.Select(x =>
                    $"{Text(x.At.AddSeconds(x.Count))} {Text(x.At.AddMinutes(x.Count))} {Text(x.At.AddHours(-x.Count))} "
                    + $"{Text(x.At.AddSeconds(-x.Count))} {Text(x.At.AddHours(x.Count))}"
                ),
            ]
        );
    }

    [Test]
    public async Task What_is_known_by_heart_is_right() =>
        await AssertSameOnBoth(
            async session =>
            {
                await Add(session, 1, Noon);
                var read = new List<string>();

                foreach (
                    var (at, count) in new (string At, int Count)[]
                    {
                        ("2028-02-28 23:59:59.999999", 1),
                        ("2027-02-28 23:59:59.999999", 1),
                        ("2026-12-31 23:59:59.000001", 1),
                        ("1969-12-31 23:59:59.999999", 1),
                        ("2026-01-01 00:00:00.000000", int.MaxValue),
                        ("2026-01-01 00:00:00.000001", int.MinValue),
                    }
                )
                {
                    // The hours of the last two are beyond the calendar.
                    await session.AddMoved(2, At(at), Wall(At(at)), count);
                    var x = (await session.OfRows(0, "UTC")).Single(y => y.Id == 2);
                    read.Add(Text(x.Ends));
                    await session.DeleteLease(2);
                }

                return read;
            },
            "2028-02-29 00:00:00.999999",
            "2027-03-01 00:00:00.999999",
            "2027-01-01 00:00:00.000001",
            "1970-01-01 00:00:00.999999",
            "2094-01-19 03:14:07.000000",
            "1957-12-13 20:45:52.000001"
        );

    [Test]
    public async Task The_order_and_the_equality_of_what_is_moved_are_those_of_the_instants()
    {
        var leases = Instants.Select((x, i) => (Id: i + 1, Until: At(x))).ToList();
        var counts = new[] { 0, 1, -1, 86_400 };

        // Each of them is sought, and every one before it comes in order.
        var expected = counts
            .SelectMany(x =>
                leases.Select(y =>
                {
                    var moved = y.Until.AddSeconds(x);

                    var before = leases
                        .Where(z => z.Until.AddSeconds(x) < moved)
                        .OrderBy(z => z.Until)
                        .Select(z => z.Id);

                    return $"{y.Id}: {Ids(before)}";
                })
            )
            .ToArray();

        await AssertSameOnBoth(
            async session =>
            {
                foreach (var (id, until) in leases)
                {
                    await Add(session, id, until);
                }

                var read = new List<string>();

                foreach (var count in counts)
                {
                    foreach (var (_, until) in leases)
                    {
                        var moved = until.AddSeconds(count);
                        var same = await session.EndingAt(moved, count);
                        var before = await session.EndingBefore(moved, count);
                        read.Add($"{Ids(same.Select(x => x.Id))}: {Ids(before.Select(x => x.Id))}");
                    }
                }

                return read;
            },
            expected
        );
    }

    [Test]
    public async Task The_first_and_the_last_instant_stay_and_a_missing_side_is_missing() =>
        await AssertSameOnBoth(
            async session =>
            {
                await Add(session, 1, Noon);
                var read = new List<string>();

                var cases = new (DateTime? At, int? Count)[]
                {
                    (DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc), 5),
                    (Last, -5),
                    (Last, int.MaxValue),
                    (First, 5),
                    (First, int.MinValue),
                    (null, 1),
                    (Noon, null),
                };

                foreach (var (at, count) in cases)
                {
                    var wall = at is { } present ? Wall(present) : (DateTime?)null;
                    var x = (await session.Moved(at, wall, count)).Single();

                    read.Add(
                        $"{Text(x.S)} {Text(x.M)} {Text(x.H)} {Text(x.WallS)} {Text(x.WallH)}"
                    );
                }

                return read;
            },
            [
                .. Enumerable.Repeat(string.Join(' ', Enumerable.Repeat(Text(Last), 5)), 3),
                .. Enumerable.Repeat(string.Join(' ', Enumerable.Repeat(Text(First), 5)), 2),
                "- - - - -",
                "- - - - -",
            ]
        );

    [Test]
    public async Task On_SQLite_an_instant_past_the_ends_of_the_calendar_fails_the_statement()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();
        await Add(session, 1, Noon);

        foreach (
            var (at, count) in new[]
            {
                (Last.AddSeconds(-1), 1),
                (Last.AddSeconds(-1), 2),
                (First.AddSeconds(1), -1),
                (First.AddSeconds(1), -2),
            }
        )
        {
            await Assert
                .That(async () => await session.AddMoved(2, at, Wall(Noon), count))
                .Throws<DbException>()
                .WithMessageContaining("timestamp out of range")
                .Because($"{Text(at)} {count}");

            await Assert
                .That(async () => await session.Moved(at, null, count))
                .Throws<DbException>()
                .WithMessageContaining("timestamp out of range")
                .Because($"{Text(at)} {count}");
        }

        // A condition too, which reads no such instant.
        foreach (var count in new[] { int.MaxValue, int.MinValue })
        {
            await Assert
                .That(async () => await session.Moved(Noon, null, count))
                .Throws<DbException>()
                .WithMessageContaining("timestamp out of range")
                .Because($"{count}");
        }

        await Add(session, 3, Last.AddSeconds(-1));

        await Assert
            .That(async () => await session.EndingBefore(Noon, 2))
            .Throws<DbException>()
            .WithMessageContaining("timestamp out of range");
    }

    [Test]
    public async Task On_PostgreSql_it_goes_on_past_the_ends_of_the_calendar()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await Add(session, 1, Noon);
        await session.AddMoved(2, Last.AddSeconds(-1), Wall(Noon), 1);
        await session.AddMoved(3, Last.AddSeconds(-1), Wall(Noon), 2);

        var stored = await harness.RowsAsync(
            """SELECT ("until" AT TIME ZONE 'UTC')::text || ' ' || ("until" = 'infinity') FROM "leases"."lease" WHERE "id" > 1 ORDER BY "id" """
        );

        await Assert
            .That(string.Join(", ", stored))
            .IsEqualTo("9999-12-31 23:59:59.999999 false, 10000-01-01 00:00:00.999999 false");

        await Assert
            .That(async () => await session.Moved(Last.AddSeconds(-1), null, 2))
            .Throws<Exception>();

        // Out of the range of PostgreSQL itself.
        await Assert
            .That(async () => await session.Moved(Noon, null, int.MaxValue))
            .Throws<DbException>()
            .WithMessageContaining("timestamp out of range");
    }

    [Test]
    public async Task It_is_computed_in_every_clause() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddLease(1, Noon, Noon.AddTicks(10), Noon, Wall(Noon), 90, 2, 3);
                await session.AddLease(2, Noon, Noon, null, Wall(Noon), 1, -1, null);
                await session.AddLease(3, Noon, Noon.AddHours(6), Noon, Wall(Noon), 0, 0, 0);
                var read = new List<string>();

                foreach (var x in await session.OfRows(5, "America/Sao_Paulo"))
                {
                    read.Add(
                        $"{x.Id} {Text(x.Ends)} {Text(x.Back)} {Text(x.Maybe)} {Text(x.Closes)} {Text(x.Chained)} "
                            + $"{Text(x.Own)} {Text(x.OwnWall)} {x.Shown:HH:mm:ss.ffffff} {Text(x.Called)} {x.Counted}"
                    );
                }

                read.AddRange(
                    (await session.ByEnd()).Select(x => $"{Text(x.Ends)} {x.Many} {Text(x.Last)}")
                );

                read.AddRange(
                    (await session.LeaseEnds()).Select(x => $"{Text(x.Ends)} {Text(x.Closes)}")
                );

                read.Add(
                    Ids(
                        (await session.WithinDay(new DateOnly(2026, 3, 1), "UTC")).Select(x => x.Id)
                    )
                );

                read.Add(
                    Ids((await session.OfEnds(Noon.AddMinutes(90))).Select(x => x.Id).Order())
                );

                read.Add(
                    Ids(
                        (await session.OfWallEnds(Wall(Noon.AddHours(1)))).Select(x => x.Id).Order()
                    )
                );

                return read;
            },
            "2 2026-03-01 12:05:00.000000 2026-03-01 12:00:01.000000 - - 2026-03-01 12:55:01.000000 2026-03-01 12:01:00.000000 2026-03-01 13:00:00.000000 09:05:00.000000 - 300",
            "1 2026-03-01 12:05:00.000001 2026-03-01 11:59:58.000001 2026-03-01 12:00:03.000001 2026-03-01 13:00:00.000000 2026-03-01 12:55:01.000001 2026-03-01 13:30:00.000000 2026-03-01 13:00:00.000000 09:05:00.000001 2026-03-01 12:03:00.000001 300",
            "3 2026-03-01 18:05:00.000000 2026-03-01 18:00:00.000000 2026-03-01 18:00:00.000000 2026-03-01 13:00:00.000000 2026-03-01 18:55:01.000000 2026-03-01 12:00:00.000000 2026-03-01 13:00:00.000000 15:05:00.000000 2026-03-01 18:00:00.000000 300",
            "2026-03-01 13:00:00.000000 1 2026-03-01 12:00:01.000000",
            "2026-03-01 13:00:00.000001 1 2026-03-01 12:01:30.000000",
            "2026-03-01 19:00:00.000000 1 2026-03-01 12:00:00.000000",
            "2026-03-01 12:01:30.000001 2026-03-01 11:00:00.000000",
            "2026-03-01 12:00:01.000000 -",
            "2026-03-01 18:00:00.000000 2026-03-01 11:00:00.000000",
            "1 2",
            "2 3",
            ""
        );

    [Test]
    public async Task A_table_keeps_it_in_a_column() =>
        await AssertSameOnBoth(
            async session =>
            {
                var at = At("2028-02-28 23:59:59.999999");
                await session.AddRental(1, at, Wall(at), 1);
                await session.AddRental(2, at, Wall(at), -1);

                return
                [
                    .. (await session.Rentals()).Select(x =>
                        $"{x.Id} {Text(x.Finish)} {Text(x.WallFinish)}"
                    ),
                ];
            },
            "2 2028-02-28 22:59:59.999999 2028-02-29 00:00:00.999999",
            "1 2028-02-29 00:59:59.999999 2028-02-28 23:59:58.999999"
        );

    [Test]
    public async Task A_mutation_moves_the_instant_of_a_row() =>
        await AssertSameOnBoth(
            async session =>
            {
                await session.AddLease(1, Noon, Noon.AddTicks(10), null, Wall(Noon), 0, 0, null);
                await session.Extend(1, 15);
                await session.Shorten(1, 31);
                var x = (await session.OfRows(0, "UTC")).Single();

                return [$"{Text(x.Ends)} {Text(x.OwnWall)} {Text(x.Closes)}"];
            },
            "2026-03-01 12:14:30.000001 2026-03-01 13:15:00.000000 -"
        );

    [Test]
    public async Task The_clock_of_the_database_is_moved() =>
        await AssertSameOnBoth(
            async session =>
            {
                var now = DateTime.UtcNow;
                await Add(session, 1, now.AddHours(-1));
                await Add(session, 2, now.AddHours(1));
                var read = new List<string>();

                foreach (var count in new[] { 30, 7200, -7200 })
                {
                    read.Add(Ids((await session.Expired(count)).Select(x => x.Id).Order()));
                    read.Add(Ids((await session.ExpiredSlowly(count)).Select(x => x.Id).Order()));
                }

                return read;
            },
            "1",
            "1",
            "",
            "",
            "1 2",
            "1 2"
        );

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_check_computes_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var wall = Wall(Noon);
        await session.AddToken(1, Noon, Noon.AddSeconds(30), wall, 30);
        await session.AddToken(2, Noon, Noon.AddHours(1), wall, 30);

        foreach (
            var (until, shown) in new[]
            {
                (Noon.AddSeconds(30).AddTicks(-10), wall),
                (Noon.AddHours(1).AddTicks(10), wall),
                (Noon.AddSeconds(30), Wall(At("2025-12-31 23:59:00.000000"))),
            }
        )
        {
            await Assert
                .That(async () => await session.AddToken(3, Noon, until, shown, 30))
                .Throws<DbException>()
                .WithMessageContaining("constraint");
        }
    }

    [Test]
    public async Task A_migration_holds_it_in_a_check_an_index_and_a_data_statement()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(
            postgres.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory(Jobs, JobEnds, JobRules));

        await using var sqlite = SqliteAppliedDatabase.Create();
        var onSqlite = await sqlite.ApplyAsync(Jobs, JobEnds, JobRules);
        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(onSqlite.Refusal?.Message).IsNull();

        var onPostgresIndexes = await postgres.RowsAsync(
            "SELECT indexdef FROM pg_indexes WHERE indexname = 'job_own'"
        );

        var ofSqliteIndexes = await sqlite.RowsAsync(
            "SELECT sql FROM sqlite_master WHERE name = 'job_own'"
        );

        await Assert.That(onPostgresIndexes.Single()).Contains("abs(wait)");
        await Assert.That(ofSqliteIndexes.Single()).Contains("\"abs\"(\"wait\")");

        const string Row = "2026-02-28 22:59:59.999999 2026-03-01 00:04:59.999999";

        var onPostgres = await postgres.RowsAsync(
            "SELECT (starts AT TIME ZONE 'UTC')::text || ' ' || (until AT TIME ZONE 'UTC')::text FROM app.job"
        );

        var ofSqlite = await sqlite.RowsAsync("SELECT starts || ' ' || until FROM \"app.job\"");

        await Assert.That(string.Join('\n', onPostgres)).IsEqualTo(Row);
        await Assert.That(string.Join('\n', ofSqlite)).IsEqualTo(Row);
    }

    // The parentheses are needed: '??' and '? :' would take the sum for their last value (106).
    [Test]
    [Arguments("this.closed ?? this.starts")]
    [Arguments("this.closed is null ? this.starts : this.closed ?? this.starts")]
    public async Task What_create_writes_moves_the_whole_of_a_fallback_and_of_a_choice(
        string begins
    )
    {
        using var project = new AuthoredProject();

        var made = project.Create(
            $$"""
            module app

            entity Job { id: Int @primary; starts: DateTime; closed: DateTime?; length: Int; rules { index(frees); index(ends) } }

            extension Job {
              begins { {{begins}} }
              ends @stored { this.begins + minutes(this.length) }
              frees { this.begins - hours(1) }
            }
            """
        );

        const string Rows = """
            module app

            insert Job j { j.id = 1; j.starts = "2026-03-01T12:00:00Z"; j.length = 5 }
            insert Job j { j.id = 2; j.starts = "2026-03-01T12:00:00Z"; j.closed = "2026-03-01T14:00:00Z"; j.length = 5 }
            """;

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(made, Rows), SqliteDirectory(made, Rows));

        var onPostgres = await databases.PostgreSql.RowsAsync(
            "SELECT (ends AT TIME ZONE 'UTC')::text FROM app.job ORDER BY id"
        );

        var ofSqlite = await databases.Sqlite.RowsAsync("SELECT ends FROM \"app.job\" ORDER BY id");

        await Assert
            .That(string.Join('\n', onPostgres))
            .IsEqualTo("2026-03-01 12:05:00\n2026-03-01 14:05:00");

        await Assert
            .That(string.Join('\n', ofSqlite))
            .IsEqualTo("2026-03-01 12:05:00.000000\n2026-03-01 14:05:00.000000");
    }

    [Test]
    public async Task On_PostgreSql_the_index_serves_the_instant_that_stands_alone()
    {
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await using var factory = GoodbPostgres.CreateSessionFactory(
            harness.ConnectionString,
            log.ForPostgreSql()
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Expired(30);
        var alone = log.Entries[^1].Sql;
        await session.ExpiredSlowly(30);
        var moved = log.Entries[^1].Sql;
        await session.OfEnds(Noon);
        var ends = log.Entries[^1].Sql;
        await session.OfWallEnds(Wall(Noon));
        var wallEnds = log.Entries[^1].Sql;

        async Task<string> PlanOf(string rows, string sql, string type, string value) =>
            string.Join(
                '\n',
                await harness.RowsAsync(
                    $"{rows}SET plan_cache_mode = force_generic_plan; PREPARE asked({type}) AS {sql}; EXPLAIN EXECUTE asked({value})"
                )
            );

        var ofAlone = await PlanOf(ManyLeases, alone, "integer", "30");
        var ofMoved = await PlanOf(string.Empty, moved, "integer", "30");
        var ofEnds = await PlanOf(string.Empty, ends, "timestamptz", "'2026-01-01Z'");
        var ofWallEnds = await PlanOf(string.Empty, wallEnds, "timestamp", "'2026-01-01'");

        await Assert.That(ofAlone).Matches(@"Index Cond: \(until < \(now\(\) - make_interval");
        await Assert.That(ofMoved).DoesNotContain("Index Cond");
        await Assert.That(ofEnds).Matches(@"Index Cond: .*starts AT TIME ZONE 'UTC'");
        await Assert.That(ofWallEnds).Matches(@"Index Cond: .*wall \+ ");
    }

    [Test]
    public async Task On_SQLite_the_index_serves_the_instant_that_stands_alone()
    {
        var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await using var factory = GoodbSqlite.CreateSessionFactory(
            harness.ConnectionString,
            log.ForSqlite()
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Expired(30);
        var alone = log.Entries[^1].Sql;
        await session.ExpiredSlowly(30);
        var moved = log.Entries[^1].Sql;
        await session.OfEnds(Noon);
        var ends = log.Entries[^1].Sql;

        async Task<string> PlanOf(string sql) =>
            await SqlitePlanAsync(harness.ConnectionString, sql);

        await Assert.That(await PlanOf(alone)).Matches(@"SEARCH .*until_idx \(until<\?\)");
        await Assert.That(await PlanOf(moved)).DoesNotContain("SEARCH");
        await Assert.That(await PlanOf(ends)).Matches(@"SEARCH .*ends_idx \(<expr><\?\)");
    }

    // A connection of its own has none of the functions of the provider, which a plan only looks for.
    private static async Task<string> SqlitePlanAsync(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();

        connection.CreateFunction(
            "goodb_add_seconds",
            static (string? at, long? _) => at,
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

    private static async Task Add(ISession session, int id, DateTime until) =>
        await session.AddLease(id, Noon, until, null, Wall(Noon), 0, 0, null);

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

    private static DateTime At(string text) =>
        DateTime.Parse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal
        );

    private static DateTime Wall(DateTime at) => DateTime.SpecifyKind(at, DateTimeKind.Unspecified);

    private static string Text(DateTime? at) =>
        at?.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture) ?? "-";
}
