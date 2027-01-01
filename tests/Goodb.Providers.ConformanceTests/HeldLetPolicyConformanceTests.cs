using System.Globalization;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A <c>let</c> before <c>from</c> that is computed from another one (107, #406). What computes from a held value in the
/// filter may not run before the policy, so PostgreSQL read all the rows of the tenant. Held, it is a limit of the index.
/// </summary>
public sealed partial class HeldLetPolicyConformanceTests
{
    // A rehearsal every half an hour, in two studios by turns.
    private const int RehearsalsOfADay = 24;

    private const string ManyRehearsals = """
        INSERT INTO isolation.studio (tenant_id, id, tz)
        SELECT '11111111-1111-1111-1111-111111111111', i, 'America/Sao_Paulo' FROM generate_series(1, 2) i;
        INSERT INTO isolation.rehearsal (tenant_id, id, studio_id, starts)
        SELECT '11111111-1111-1111-1111-111111111111', i, 1 + i % 2, TIMESTAMPTZ '2026-01-01 00:00:00Z' + i * INTERVAL '30 minutes'
        FROM generate_series(1, 20000) i;
        ANALYZE isolation.studio; ANALYZE isolation.rehearsal
        """;

    private const string ManyRehearsalsOnSqlite = """
        INSERT INTO "isolation.studio" (tenant_id, id, tz)
        SELECT '11111111-1111-1111-1111-111111111111', column1, 'America/Sao_Paulo' FROM (VALUES (1), (2));
        INSERT INTO "isolation.rehearsal" (tenant_id, id, studio_id, starts)
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 20000)
        SELECT '11111111-1111-1111-1111-111111111111', i, 1 + i % 2,
            strftime('%Y-%m-%d %H:%M:%f000', '2026-01-01', '+' || (i * 30) || ' minutes')
        FROM n
        """;

    private static readonly Guid North = IsolatedSchool.North;

    private static readonly DateOnly Day = new(2026, 7, 1);

    [Test]
    [Arguments("force_custom_plan")]
    [Arguments("force_generic_plan")]
    public async Task Under_a_policy_the_index_serves_both_limits(string planning)
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await school.ExecuteAsOwnerAsync(ManyRehearsals);
        using var log = new RecordedLog();

        await using var sessions = GoodbPostgres.CreateSessionFactory(
            school.ApplicationConnection,
            log.ForPostgreSql()
        );

        await using (var session = await sessions.OpenSessionAsync(IsolatedSchool.ValuesOf(North)))
        {
            var rows = await session.IsolatedRehearsalsOf(1, Day, Day.AddDays(1));

            await Assert.That(rows.Count).IsEqualTo(RehearsalsOfADay);
        }

        var sent = log.Entries.Last(x => x.Properties.ContainsKey("Sql")).Sql;
        var plan = await PlanAsync(school.ApplicationConnection, planning, sent);
        var limits = string.Join('\n', plan.Split('\n').Where(x => x.Contains("Index Cond:")));
        using var all = Assert.Multiple();

        await Assert.That(limits).Contains("starts >=").And.Contains("starts <").Because(plan);
        await Assert.That(RehearsalsRead(plan)).IsEqualTo(RehearsalsOfADay).Because(plan);
    }

    [Test]
    public async Task On_SQLite_the_index_serves_both_limits()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await harness.ExecuteAsync(ManyRehearsalsOnSqlite);
        using var log = new RecordedLog();

        await using var sessions = GoodbSqlite.CreateSessionFactory(
            harness.ConnectionString,
            log.ForSqlite()
        );

        await using var session = await sessions.OpenSessionAsync(IsolatedSchool.ValuesOf(North));
        var rows = await session.IsolatedRehearsalsOf(1, Day, Day.AddDays(1));
        var sent = log.Entries.Last(x => x.Properties.ContainsKey("Sql")).Sql;
        var plan = await SqliteQueryPlan.OfAsync(harness.ConnectionString, sent);

        await Assert.That(rows.Count).IsEqualTo(RehearsalsOfADay);

        await Assert
            .That(plan)
            .Matches(
                @"SEARCH r USING .*\(tenant_id=\? AND studio_id=\? AND starts>\? AND starts<\?\)"
            );
    }

    [Test]
    public async Task On_PostgreSql_it_is_one_value_in_every_place()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await school.ExecuteAsOwnerAsync(ManyRehearsals);
        await using var session = await school.OpenAsync(North);

        await AssertInUseAsync(session);
    }

    [Test]
    public async Task On_SQLite_it_is_one_value_in_every_place()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await harness.ExecuteAsync(ManyRehearsalsOnSqlite);
        await using var sessions = GoodbSqlite.CreateSessionFactory(harness.ConnectionString);
        await using var session = await sessions.OpenSessionAsync(IsolatedSchool.ValuesOf(North));

        await AssertInUseAsync(session);
    }

    private static async Task AssertInUseAsync(ISession session)
    {
        var studios = await session.IsolatedStudiosInUse(Day);

        // The day begins at 03:00 UTC, with the rehearsal 8694.
        await Assert
            .That(studios.Select(x => $"{x.Id} {x.Later} {x.IsPast}"))
            .IsEquivalentTo(["1 5654 True", "2 5653 True"]);

        await Assert
            .That((await session.IsolatedRehearsalsSince(Day)).Count)
            .IsEqualTo(5654 + 5653);
        await Assert.That((await session.IsolatedRehearsalsSince(null)).Count).IsEqualTo(20000);
    }

    private static async Task<string> PlanAsync(
        string connectionString,
        string planning,
        string sql
    )
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using (var settings = connection.CreateCommand())
        {
            settings.CommandText =
                $"SELECT set_config('{TenantApplication.Tenant}', '{North}', false), set_config('plan_cache_mode', '{planning}', false)";

            await settings.ExecuteNonQueryAsync();
        }

        await using var command = connection.CreateCommand();

        command.CommandText =
            $"PREPARE rehearsed(date, date, uuid, integer) AS {sql}; EXPLAIN (ANALYZE, COSTS OFF, TIMING OFF) EXECUTE rehearsed('2026-07-01', '2026-07-02', '{North}', 1)";

        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();

        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        return string.Join('\n', lines);
    }

    // What the scan gave, and what it read and left out.
    private static int RehearsalsRead(string plan)
    {
        var scan = plan[plan.IndexOf("on rehearsal", StringComparison.Ordinal)..];
        var left = RowsLeftOut().Match(scan);

        return int.Parse(RowsGiven().Match(scan).Groups["rows"].Value, CultureInfo.InvariantCulture)
            + (
                left.Success
                    ? int.Parse(left.Groups["rows"].Value, CultureInfo.InvariantCulture)
                    : 0
            );
    }

    [GeneratedRegex(@"actual rows=(?<rows>\d+)")]
    private static partial Regex RowsGiven();

    [GeneratedRegex(@"Rows Removed by Filter: (?<rows>\d+)")]
    private static partial Regex RowsLeftOut();
}
