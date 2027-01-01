using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Store;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A function of the database in a value that the SQL reads more than once is called once for each row (#384). These read a
/// table, and count their calls. They are <c>STABLE</c>: PostgreSQL copies no call of a <c>VOLATILE</c> one.
/// </summary>
public sealed class CallReadOnceConformanceTests
{
    private const string Functions = """
        CREATE SEQUENCE public.goodb_calls;
        CREATE FUNCTION public.goodb_debt_of(customer integer) RETURNS numeric LANGUAGE plpgsql STABLE AS
          'BEGIN PERFORM nextval(''public.goodb_calls''); RETURN (SELECT coalesce(sum(o.total), 0) FROM store."order" o WHERE o.customer_id = customer); END';
        CREATE FUNCTION public.goodb_code_of(customer integer) RETURNS text LANGUAGE plpgsql STABLE AS
          'BEGIN PERFORM nextval(''public.goodb_calls''); RETURN (SELECT max(o.quantity)::text FROM store."order" o WHERE o.customer_id = customer); END';
        CREATE FUNCTION public.goodb_zone_of(customer integer) RETURNS text LANGUAGE plpgsql STABLE AS
          'BEGIN PERFORM nextval(''public.goodb_calls''); RETURN (SELECT CASE WHEN count(*) > 1 THEN ''Asia/Kolkata'' ELSE ''UTC'' END FROM store."order" o WHERE o.customer_id = customer); END';
        """;

    // What is asked, and the rows that it is asked for: there are three customers and five orders, and no order of Cyd.
    private static readonly Dictionary<string, (Func<ISession, Task<string>> Ask, int Rows)> Reads =
        new()
        {
            ["fit"] = (
                async x =>
                    Text(
                        (await x.CustomersWithRestOfACall()).Select(y =>
                            (object?)(int)(y.Value * 10)
                        )
                    ),
                3
            ),
            ["text"] = (
                async x =>
                    Text((await x.CustomersWithWholeOfACall()).Select(y => (object?)y.Value)),
                3
            ),
            ["zone"] = (
                async x =>
                    Text(
                        (
                            await x.CustomersInZoneOfACall(
                                new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc)
                            )
                        ).Select(y => (object?)y.Value.Hour)
                    ),
                3
            ),
            ["day"] = (
                async x =>
                    Text((await x.OrdersAtZoneOfACall()).Select(y => (object?)y.Value.Minute)),
                5
            ),
            ["average"] = (async x => Text([(await x.AverageOfACall()).Value]), 3),
        };

    [Test]
    [Arguments("fit", "698|-900|0")]
    [Arguments("text", "5|4|")]
    [Arguments("zone", "17|12|12")]
    [Arguments("day", "30|30|30|0|30")]
    [Arguments("average", "4.5")]
    public async Task PostgreSql_calls_it_once_for_each_row(string value, string expected)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await harness.ExecuteAsync(Functions);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);
        var (ask, rows) = Reads[value];

        await Assert.That(await ask(session)).IsEqualTo(expected);

        var next = await harness.RowsAsync("SELECT nextval('public.goodb_calls')::text");

        await Assert
            .That(int.Parse(next.Single(), CultureInfo.InvariantCulture) - 1)
            .IsEqualTo(rows);
    }

    [Test]
    [Arguments("fit", "698|-900|0")]
    [Arguments("text", "5|4|")]
    [Arguments("zone", "17|12|12")]
    [Arguments("day", "30|30|30|0|30")]
    [Arguments("average", "4.5")]
    public async Task Sqlite_calls_it_once_for_each_row(string value, string expected)
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        var calls = 0;

        T Counted<T>(T result)
        {
            calls++;

            return result;
        }

        // What the functions of PostgreSQL find in the same orders.
        await using var factory = GoodbSqlite.CreateSessionFactory(
            harness.ConnectionString,
            new SqliteOptions
            {
                ConfigureConnection = connection =>
                {
                    connection.CreateFunction(
                        "goodb_debt_of",
                        (long x) =>
                            Counted(
                                x switch
                                {
                                    1 => "30.70",
                                    2 => "100",
                                    _ => "0",
                                }
                            )
                    );

                    connection.CreateFunction(
                        "goodb_code_of",
                        (long x) =>
                            Counted(
                                x switch
                                {
                                    1 => "5",
                                    2 => "4",
                                    _ => null,
                                }
                            )
                    );

                    connection.CreateFunction(
                        "goodb_zone_of",
                        (long x) => Counted(x == 1 ? "Asia/Kolkata" : "UTC")
                    );
                },
            }
        );

        await using var session = await factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);
        var (ask, rows) = Reads[value];

        await Assert.That(await ask(session)).IsEqualTo(expected);
        await Assert.That(calls).IsEqualTo(rows);
    }

    private static string Text(IEnumerable<object?> values) =>
        string.Join('|', values.Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)));
}
