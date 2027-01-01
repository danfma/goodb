using System.Globalization;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.DayBook;
using Goodb.Providers.ConformanceTests.Schema.JsonValues;
using Goodb.Providers.ConformanceTests.Schema.Stash;
using Goodb.Providers.ConformanceTests.Schema.Store;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A query in a value that the SQL reads more than once runs once for each row (#369). PostgreSQL pulls a subquery that
/// only names a value up, and copies the value to each place that reads the name.
/// </summary>
public sealed class QueryReadOnceConformanceTests
{
    // The query in each value reads its rows as 'o'.
    private static readonly Dictionary<string, Func<ISession, Task>> Queries = new()
    {
        ["sum"] = async x => await x.CustomersWithSum(),
        ["average"] = async x => await x.CustomersWithAverage(),
        ["rest"] = async x => await x.CustomersWithRest(),
        ["choice"] = async x => await x.CustomersWithChoice(),
        ["whole"] = async x => await x.CustomersWithWholeRead(),
        ["real"] = async x => await x.CustomersWithRealRead(),
        ["decimal"] = async x => await x.CustomersWithDecimalRead(),
        ["date"] = async x => await x.CustomersWithDateRead(),
        ["suffix"] = async x => await x.CustomersWithSuffix(),
        ["let"] = async x => await x.CustomersWithSumReadTwice(),
        ["zone"] = async x => await x.TimesInZoneOfAQuery(),
        ["instants"] = async x => await x.ShelvesWithChosenInstants(),
        ["map"] = async x => await x.ChosenTitleCounts(),
        ["document"] = async x => await x.ChosenDocument(),
        ["average of sums"] = async x => await x.CustomersWithAverageOfSums(),
        ["average of counts"] = async x => await x.CustomersWithAverageOfCounts(),
        ["average of greatest"] = async x => await x.CustomersWithAverageOfGreatest(),
        ["average of one count"] = async x => await x.CustomersWithAverageOfOneCount(),
        ["average of a page"] = async x => await x.CustomersWithAverageOfAPage(),
        ["average after a let"] = async x => await x.CustomersWithAverageAfterALet(),
        ["told apart"] = async x => await x.GreatestToldApart(),
    };

    [Test]
    [Arguments("sum")]
    [Arguments("average")]
    [Arguments("rest")]
    [Arguments("choice")]
    [Arguments("whole")]
    [Arguments("real")]
    [Arguments("decimal")]
    [Arguments("date")]
    [Arguments("let")]
    [Arguments("zone")]
    [Arguments("instants")]
    [Arguments("map")]
    [Arguments("suffix")]
    [Arguments("document")]
    [Arguments("average of sums")]
    [Arguments("average of counts")]
    [Arguments("average of greatest")]
    [Arguments("average of one count")]
    [Arguments("average of a page")]
    [Arguments("average after a let")]
    [Arguments("told apart")]
    public async Task PostgreSql_plans_the_query_once(string value)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        using var log = new RecordedLog();

        await using var factory = GoodbPostgres.CreateSessionFactory(
            harness.ConnectionString,
            log.ForPostgreSql()
        );

        await using var session = await factory.OpenSessionAsync();

        await Queries[value](session);

        var plan = string.Join(
            '\n',
            await harness.RowsAsync(
                "EXPLAIN (GENERIC_PLAN, COSTS OFF) "
                    + log.Entries.Single(x => x.Properties.ContainsKey("Sql")).Sql
            )
        );

        await Assert
            .That(Regex.Count(plan, @"Scan[^\n]* on \S+ o(_\d+)?(\n|$)"))
            .IsEqualTo(1)
            .Because(plan);
    }

    [Test]
    [Arguments("sum")]
    [Arguments("suffix")]
    [Arguments("whole")]
    [Arguments("zone")]
    [Arguments("instants")]
    [Arguments("map")]
    [Arguments("document")]
    [Arguments("average of sums")]
    [Arguments("average of counts")]
    [Arguments("average of greatest")]
    [Arguments("average of one count")]
    [Arguments("average of a page")]
    [Arguments("average after a let")]
    [Arguments("told apart")]
    public async Task Sqlite_plans_the_query_once(string value)
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        using var log = new RecordedLog();
        var opened = new List<SqliteConnection>();

        // The connection of the session, which has the functions of the provider.
        await using var factory = GoodbSqlite.CreateSessionFactory(
            harness.ConnectionString,
            new SqliteOptions { LoggerFactory = log, ConfigureConnection = opened.Add }
        );

        await using var session = await factory.OpenSessionAsync();

        await Queries[value](session);

        await using var command = opened[^1].CreateCommand();

        command.CommandText =
            "EXPLAIN QUERY PLAN " + log.Entries.Single(x => x.Properties.ContainsKey("Sql")).Sql;

        await using var reader = await command.ExecuteReaderAsync();
        var plan = new List<string>();

        while (await reader.ReadAsync())
        {
            plan.Add(reader.GetString(3));
        }

        await Assert
            .That(plan.Count(x => Regex.IsMatch(x, "^(SCAN|SEARCH) o( |$)")))
            .IsEqualTo(1)
            .Because(string.Join('\n', plan));
    }

    // Ada has four orders, Bob and Cyd one each, and Dee one whose code is a day.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_values_are_those_of_the_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);
        await session.AddOrder(6, 3, 1.5m, 1, new DateOnly(2026, 5, 1), "7");
        await session.AddCustomer(4, "dee", 1m);
        await session.AddOrder(7, 4, 2m, 1, new DateOnly(2026, 5, 2), "2026-02-03");

        var sums = await session.CustomersWithSum();
        var averages = await session.CustomersWithAverage();
        var rests = await session.CustomersWithRest();
        var choices = await session.CustomersWithChoice();
        var twice = await session.CustomersWithSumReadTwice();
        var wholes = await session.CustomersWithWholeRead();
        var reals = await session.CustomersWithRealRead();
        var decimals = await session.CustomersWithDecimalRead();
        var days = await session.CustomersWithDateRead();
        var suffixes = await session.CustomersWithSuffix();

        await Assert
            .That(sums.Select(x => x.Value).SequenceEqual([510.15m, 10000m, 2.25m, 4m]))
            .IsTrue();

        await Assert
            .That(averages.Select(x => x.Value).SequenceEqual([7.675m, 100m, 1.5m, 2m]))
            .IsTrue();

        await Assert
            .That(rests.Select(x => x.Value).SequenceEqual([69.8m, -90m, -1.5m, -1m]))
            .IsTrue();

        await Assert.That(choices.Select(x => x.Value).SequenceEqual([201m, 20m, 0m, 2m])).IsTrue();

        await Assert
            .That(
                twice
                    .Select(x => (x.Id, x.Value, x.Rest))
                    .SequenceEqual([
                        (3, 1.5m, -1.5m),
                        (4, 2m, -1m),
                        (1, 30.7m, 69.8m),
                        (2, 100m, -90m),
                    ])
            )
            .IsTrue();

        await Assert
            .That(wholes.Select(x => x.Value).SequenceEqual([null, null, 7, null]))
            .IsTrue();

        await Assert
            .That(reals.Select(x => x.Value).SequenceEqual([null, null, 7d, null]))
            .IsTrue();

        await Assert
            .That(decimals.Select(x => x.Value).SequenceEqual([null, null, 7m, null]))
            .IsTrue();

        await Assert
            .That(
                days.Select(x => x.Value)
                    .SequenceEqual([null, null, null, new DateOnly(2026, 2, 3)])
            )
            .IsTrue();

        await Assert
            .That(suffixes.Select(x => x.Value).SequenceEqual([false, false, false, false]))
            .IsTrue();
    }

    // The greatest quantity of Ada is 5 and that of Bob is 4, and Cyd has no order until the last query.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_averages_are_those_of_the_queries(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var greatest = await session.CustomersWithAverageOfGreatest();
        var counts = await session.CustomersWithAverageOfCounts();
        var ones = await session.CustomersWithAverageOfOneCount();
        var pages = await session.CustomersWithAverageOfAPage();
        var afterLets = await session.CustomersWithAverageAfterALet();
        var apart = await session.GreatestToldApart();
        await session.AddOrder(6, 3, 4.3m, 1, new DateOnly(2026, 5, 1), "7");
        var sums = await session.CustomersWithAverageOfSums();

        await Assert.That(greatest.Select(x => x.Value).SequenceEqual([5d, 4.5d, 4.5d])).IsTrue();

        await Assert.That(counts.Select(x => x.Value).SequenceEqual([4d, 2.5d, 5d / 3])).IsTrue();

        await Assert.That(ones.Select(x => x.Value).SequenceEqual([4d, 1d, 0d])).IsTrue();
        await Assert.That(pages.Select(x => x.Value).SequenceEqual([4d, 2.5d, 2.5d])).IsTrue();

        await Assert.That(afterLets.Select(x => x.Value).SequenceEqual([8d, 4d, 2d])).IsTrue();

        await Assert
            .That(apart.Select(x => (x.Unranked, x.Value)).SequenceEqual([(false, 2), (true, 1)]))
            .IsTrue();

        await Assert.That(sums.Select(x => x.Value).SequenceEqual([30.7m, 65.35m, 45m])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_document_that_a_query_chooses_is_read(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddJsonEvent(1, "first", "{\"v\": 5}", "x");
        await session.AddJsonEvent(2, "second", null, "x");
        await session.AddJsonChild(1, 1, null);

        var rows = await session.ChosenDocument();

        await Assert.That(rows.Select(x => x.Value).SequenceEqual([5, null])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_time_is_in_the_zone_that_a_query_gives(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var noon = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        var wall = new DateTime(2000, 1, 1);
        var day = new DateOnly(2026, 1, 15);
        await session.AddSale(1, noon, null, wall, null, day, null, 1m);
        await session.AddSale(2, noon, "Asia/Kolkata", wall, null, day, null, 1m);
        await session.AddSale(3, noon, null, wall, null, day, null, 1m);

        var rows = await session.TimesInZoneOfAQuery();

        await Assert
            .That(rows.Select(x => x.Value?.ToString("HH:mm", CultureInfo.InvariantCulture)))
            .IsEquivalentTo([null, "17:30", "17:30"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Instants_that_a_query_chooses_are_read(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShelf(1);
        await session.AddCrate(1, 1);
        var table = provider == "postgres" ? "stash.crate" : "\"stash.crate\"";

        var instants =
            provider == "postgres"
                ? "ARRAY['2026-01-02T03:04:05Z'::timestamptz, '2025-01-01T00:00:00Z'::timestamptz]"
                : "'[\"2026-01-02 03:04:05.000000\",\"2025-01-01 00:00:00.000000\"]'";

        await harness.ExecuteAsync($"UPDATE {table} SET instants = {instants}");

        var shelves = await session.ShelvesWithChosenInstants();
        var read = shelves.Single().Crates.Single().Value;

        await Assert.That(read.Select(x => x.Year).SequenceEqual([2026, 2025])).IsTrue();
        await Assert.That(read[0].Hour).IsEqualTo(3);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_aggregate_is_in_the_zone_that_a_query_gives(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var noon = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        var wall = new DateTime(2000, 1, 1);
        var day = new DateOnly(2026, 1, 15);
        await session.AddSale(1, noon, "Asia/Kolkata", wall, null, day, null, 1m);
        await session.AddSale(2, noon.AddHours(1), null, wall, null, day, null, 1m);

        var rows = await session.LastTimesInZoneOfAQuery();

        await Assert
            .That(rows.Single().Value?.ToString("HH:mm", CultureInfo.InvariantCulture))
            .IsEqualTo("18:30");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_keys_of_a_map_that_a_query_chooses_are_counted(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShelf(1);
        await session.AddCrate(1, 1);
        var table = provider == "postgres" ? "stash.crate" : "\"stash.crate\"";

        await harness.ExecuteAsync($"UPDATE {table} SET titles = '{{\"a\":\"x\",\"b\":\"y\"}}'");

        var rows = await session.ChosenTitleCounts();

        await Assert.That(rows.Single().Value).IsEqualTo(2);
    }
}
