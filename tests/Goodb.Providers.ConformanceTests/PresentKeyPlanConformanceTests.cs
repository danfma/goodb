using System.Globalization;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.PresentKeys;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// #441: on PostgreSQL an index in the usual order gives the rows of a page over an optional member one by one, where the
/// condition leaves out the missing ones, and the rest of the table is not read.
/// </summary>
public sealed partial class PresentKeyPlanConformanceTests
{
    private const int Items = 20000;

    private const string Placed = "\"published_at\" DESC NULLS LAST";

    private static readonly DateTime Since = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // Half of the items of each of two shops are published, and a tenth of all of them failed.
    private static readonly string Filling = $"""
        INSERT INTO "present_keys"."shop" ("id") VALUES (1), (2);
        INSERT INTO "present_keys"."item" ("id", "shop_id", "published_at", "failed_at", "is_hidden")
        SELECT n, n % 2 + 1,
          CASE WHEN n % 4 < 2 THEN TIMESTAMPTZ '2026-01-01 00:00:00Z' + n * INTERVAL '1 minute' END,
          CASE WHEN n % 10 = 0 THEN TIMESTAMPTZ '2025-01-01 00:00:00Z' + n * INTERVAL '1 minute' END,
          false
        FROM generate_series(1, {Items}) n;
        ANALYZE;
        """;

    [Test]
    public async Task The_usual_index_gives_the_rows_of_a_page_and_no_other()
    {
        await using var harness = await FilledAsync();
        var sql = await SentAsync(harness, async session => await session.Newest(1, Since));

        await Assert.That(sql).Contains("\"published_at\" DESC, \"i\".\"id\" DESC");

        var plan = await PlanAsync(harness, sql);

        // What the statement was before.
        var placed = await PlanAsync(harness, sql.Replace("\"published_at\" DESC", Placed));

        using var all = Assert.Multiple();
        await Assert.That(RowsRead(plan)).IsEqualTo(4).Because(plan);
        await Assert.That(plan).DoesNotContain("Sort");
        await Assert.That(RowsRead(placed)).IsGreaterThan(Items / 10).Because(placed);
        await Assert.That(placed).Contains("Sort");
    }

    [Test]
    public async Task The_usual_index_gives_the_first_of_a_queue_and_no_other()
    {
        await using var harness = await FilledAsync();
        var sql = await SentAsync(harness, async session => await session.NextFailed(Since));

        await Assert.That(sql).Contains("\"failed_at\" ASC, \"id\" ASC");

        var plan = await PlanAsync(harness, sql);

        // What the statement was before.
        var placed = await PlanAsync(
            harness,
            sql.Replace("\"failed_at\" ASC", "\"failed_at\" ASC NULLS FIRST")
        );

        using var all = Assert.Multiple();
        await Assert.That(plan).Contains("failed_at_idx");

        // The dates are all apart, and the sort by the second key looks at the one after the first.
        await Assert.That(RowsRead(plan)).IsLessThanOrEqualTo(2).Because(plan);
        await Assert.That(RowsRead(placed)).IsGreaterThan(Items / 20).Because(placed);
    }

    // As the guide says of which index serves which query.
    [Test]
    public async Task An_index_that_says_where_the_missing_ones_go_serves_the_query_that_keeps_them_alone()
    {
        await using var harness = await FilledAsync();

        await harness.ExecuteAsync(
            """
            DROP INDEX "present_keys"."item_shop_id_published_at_id_idx";
            CREATE INDEX "placed" ON "present_keys"."item" ("shop_id", "published_at" DESC NULLS LAST, "id" DESC);
            ANALYZE;
            """
        );

        var keeping = await PlanAsync(
            harness,
            await SentAsync(harness, async session => await session.NewestOfAll(1))
        );

        var filtered = await PlanAsync(
            harness,
            await SentAsync(harness, async session => await session.Newest(1, Since))
        );

        using var all = Assert.Multiple();
        await Assert.That(RowsRead(keeping)).IsEqualTo(4).Because(keeping);
        await Assert.That(filtered).Contains("Sort");
    }

    private static async Task<ProviderHarness> FilledAsync()
    {
        var harness = await ProviderHarness.CreateAsync("postgres");
        await harness.ExecuteAsync(Filling);

        return harness;
    }

    // The very statement that the session sends.
    private static async Task<string> SentAsync(
        ProviderHarness harness,
        Func<ISession, Task<IReadOnlyList<Item>>> read
    )
    {
        using var log = new RecordedLog();

        await using var factory = GoodbPostgres.CreateSessionFactory(
            harness.ConnectionString,
            log.ForPostgreSql()
        );

        await using var session = await factory.OpenSessionAsync();
        await read(session);

        return log.Entries.Single(x => x.Properties.ContainsKey("Sql")).Sql;
    }

    // The instant is the last of the parameters, and the shop, where there is one, comes before it.
    private static async Task<string> PlanAsync(ProviderHarness harness, string sql)
    {
        var instant = $"TIMESTAMPTZ '{Since:O}'";

        var bound = sql.Contains("$2", StringComparison.Ordinal)
            ? sql.Replace("$1", "1").Replace("$2", instant)
            : sql.Replace("$1", sql.Contains("\"shop_id\" =") ? "1" : instant);

        return string.Join(
            '\n',
            await harness.RowsAsync("EXPLAIN (ANALYZE, COSTS OFF, TIMING OFF) " + bound)
        );
    }

    // A plan whose scans are not recognized would pass for one that reads nothing.
    private static double RowsRead(string plan)
    {
        var scans = Scans().Matches(plan);

        return scans.Count > 0
            ? scans.Sum(x => double.Parse(x.Groups["rows"].Value, CultureInfo.InvariantCulture))
            : throw new InvalidOperationException($"No scan of the items is in the plan:\n{plan}");
    }

    [GeneratedRegex(@"Scan[^\n]* on \""?item\""?\b[^\n]*\(actual rows=(?<rows>[\d.]+) loops=1\)")]
    private static partial Regex Scans();
}
