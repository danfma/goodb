using System.Globalization;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.NestedLets;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 111, SC-002: two hundred owners are joined to two hundred thousand items, as the specification measured, by a named query and by a view that call a
/// function. With <c>@pure</c> the items of the owners alone are read, and without it all of them.
/// </summary>
public sealed partial class PureFunctionPlanConformanceTests
{
    private const int Owners = 200;
    private const int Items = 200000;

    // The owners are spread over the keys of the items, so that reading the keys in order is no way to read few of them.
    private const int Step = Items / Owners;

    [Test]
    public async Task PostgreSql_reads_the_items_of_the_owners_alone()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await FillAsync(harness, "postgres");
        using var all = Assert.Multiple();

        var (pureRows, pureOfRows) = await ReadAsync(harness, "postgres", RowsJoined);
        var (anewRows, anewOfRows) = await ReadAsync(harness, "postgres", AnewRowsJoined);

        await Assert.That(pureRows.SequenceEqual(anewRows)).IsTrue();

        // The named query is read in two places.
        await Assert.That(ItemsRead(pureOfRows)).IsEqualTo(2 * Owners).Because(pureOfRows);
        await Assert.That(ItemsRead(anewOfRows)).IsEqualTo(Items).Because(anewOfRows);

        var (pureView, pureOfView) = await ReadAsync(harness, "postgres", ViewJoined);
        var (anewView, anewOfView) = await ReadAsync(harness, "postgres", AnewViewJoined);

        await Assert.That(pureView.SequenceEqual(anewView)).IsTrue();
        await Assert.That(ItemsRead(pureOfView)).IsEqualTo(Owners).Because(pureOfView);
        await Assert.That(ItemsRead(anewOfView)).IsEqualTo(Items).Because(anewOfView);
    }

    // SQLite does not tell how many rows it read: a search by the key finds one for each owner.
    [Test]
    public async Task Sqlite_searches_the_items_by_their_key()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await FillAsync(harness, "sqlite");
        using var all = Assert.Multiple();

        var (pureRows, pureOfRows) = await ReadAsync(harness, "sqlite", RowsJoined);
        var (anewRows, anewOfRows) = await ReadAsync(harness, "sqlite", AnewRowsJoined);

        await Assert.That(pureRows.SequenceEqual(anewRows)).IsTrue();
        await Assert.That(pureOfRows).Contains("SEARCH i USING").And.DoesNotContain("SCAN i");
        await Assert.That(anewOfRows).Contains("SCAN i");

        var (pureView, pureOfView) = await ReadAsync(harness, "sqlite", ViewJoined);
        var (anewView, _) = await ReadAsync(harness, "sqlite", AnewViewJoined);

        await Assert.That(pureView.SequenceEqual(anewView)).IsTrue();
        await Assert.That(pureOfView).Contains("SEARCH i USING").And.DoesNotContain("SCAN i");
    }

    private static async Task<IReadOnlyList<string>> RowsJoined(ISession session) =>
        [.. (await session.PurelyRowsJoined()).Select(x => $"{x.Id} {x.Wide} {x.N}")];

    private static async Task<IReadOnlyList<string>> AnewRowsJoined(ISession session) =>
        [.. (await session.AnewRowsJoined()).Select(x => $"{x.Id} {x.Wide} {x.N}")];

    private static async Task<IReadOnlyList<string>> ViewJoined(ISession session) =>
        [.. (await session.PurelyViewJoined()).Select(x => $"{x.Id} {x.Wide} {x.Rest}")];

    private static async Task<IReadOnlyList<string>> AnewViewJoined(ISession session) =>
        [.. (await session.AnewViewJoined()).Select(x => $"{x.Id} {x.Wide} {x.Rest}")];

    private static async Task FillAsync(ProviderHarness harness, string provider)
    {
        var (owner, item, numbers) =
            provider == "postgres"
                ? ("nested_lets.owner", "nested_lets.item", $"generate_series(1, {Items}) AS n(i)")
                : (
                    "\"nested_lets.owner\"",
                    "\"nested_lets.item\"",
                    $"(WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < {Items}) SELECT i FROM n)"
                );

        await harness.ExecuteAsync(
            $"INSERT INTO {owner} (id, name) SELECT i, 'a' FROM {numbers} WHERE i % {Step} = 0"
        );

        await harness.ExecuteAsync(
            $"INSERT INTO {item} (id, owner_id) SELECT i, {Step} FROM {numbers}"
        );

        // SQLite searches by the key without it, and a connection of no session has no collation of a decimal.
        if (provider == "postgres")
        {
            await harness.ExecuteAsync("ANALYZE");
        }
    }

    // The rows, and the plan of the very statement that the session sent, which binds nothing.
    private static async Task<(IReadOnlyList<string> Rows, string Plan)> ReadAsync(
        ProviderHarness harness,
        string provider,
        Func<ISession, Task<IReadOnlyList<string>>> read
    )
    {
        using var log = new RecordedLog();

        await using var factory =
            provider == "postgres"
                ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
                : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

        await using var session = await factory.OpenSessionAsync();
        var rows = await read(session);
        var sent = log.Entries.Single(x => x.Properties.ContainsKey("Sql")).Sql;

        var explain =
            provider == "postgres"
                ? "EXPLAIN (ANALYZE, COSTS OFF, TIMING OFF) "
                : "EXPLAIN QUERY PLAN ";

        await Assert.That(rows.Count).IsEqualTo(Owners);

        return (rows, string.Join('\n', await harness.RowsAsync(explain + sent)));
    }

    // What each scan of the table gave, for all the times that it ran.
    private static double ItemsRead(string plan) =>
        ScanOfItems()
            .Matches(plan)
            .Sum(x =>
                double.Parse(x.Groups["rows"].Value, CultureInfo.InvariantCulture)
                * double.Parse(x.Groups["loops"].Value, CultureInfo.InvariantCulture)
            );

    [GeneratedRegex(
        @"Scan[^\n]* on item\b[^\n]*\(actual rows=(?<rows>[\d.]+) loops=(?<loops>\d+)\)"
    )]
    private static partial Regex ScanOfItems();
}
