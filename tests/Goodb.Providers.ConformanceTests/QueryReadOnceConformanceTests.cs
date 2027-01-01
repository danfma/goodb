using System.Text.RegularExpressions;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.JsonValues;
using Goodb.Providers.ConformanceTests.Schema.Store;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A query in a value that the SQL reads more than once runs once for each row (#369). PostgreSQL pulls a subquery that
/// only names a value up, and copies the value to each place that reads the name.
/// </summary>
public sealed class QueryReadOnceConformanceTests
{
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
        ["document"] = async x => await x.ChosenDocument(),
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
    [Arguments("zz")]
    [Arguments("suffix")]
    [Arguments("document")]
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
            .That(Regex.Count(plan, @"Scan[^\n]* on (""order""|json_child) "))
            .IsEqualTo(1)
            .Because(plan);
    }

    [Test]
    [Arguments("sum")]
    [Arguments("suffix")]
    [Arguments("whole")]
    [Arguments("document")]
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
            .That(plan.Count(x => Regex.IsMatch(x, "^(SCAN|SEARCH) (o|c)( |$)")))
            .IsEqualTo(value == "document" ? 1 : 2)
            .Because(string.Join('\n', plan));
    }
}
