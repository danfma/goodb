using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Store;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// <c>or where</c> (102): in each combination of what is given, a row passes when it meets one of the filters that are on,
/// and never for a filter of another group.
/// </summary>
public sealed class OrWhereConformanceTests
{
    private static readonly Row[] Orders =
    [
        new(1, 1, 10.10m, 1, new DateOnly(2026, 1, 1), "A"),
        new(2, 1, 20.20m, 2, new DateOnly(2026, 2, 1), "B"),
        new(3, 1, 0.30m, 3, new DateOnly(2026, 3, 1), "A"),
        new(4, 2, 100m, 4, new DateOnly(2026, 1, 15), "Z"),
        new(5, 1, 0.10m, 5, new DateOnly(2026, 4, 1), null),
    ];

    private static readonly Person[] Customers =
    [
        new(1, "ada", 100.50m, 1),
        new(2, "bob", 10m, null),
        new(3, "cyd", 0m, 3),
    ];

    private static readonly string?[] Names = [null, "ada", "bob", "none"];

    private static readonly int?[] Numbers = [null, 0, 1, 2, 3];

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task One_filter_of_a_group_is_enough(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        foreach (var name in Names)
        {
            foreach (var rank in Numbers)
            {
                foreach (var limit in new decimal?[] { null, 10m, 500m })
                {
                    await Expect(
                        await session.EitherFilter(2, name, limit, rank).ToListAsync(),
                        c =>
                            c.Id >= 2
                            && Either(
                                (name is not null, c.Name == name),
                                (limit is not null, c.Limit >= limit),
                                (rank is not null, c.Rank == rank)
                            )
                    );
                }

                await Expect(
                    await session.EitherFilterAlone(name, rank).ToListAsync(),
                    c =>
                        Either(
                            (name is not null, c.Name == name),
                            (rank is not null, c.Rank == rank)
                        )
                );
            }
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_group_never_widens_another_condition(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        foreach (var name in Names)
        {
            foreach (var id in Numbers)
            {
                foreach (var low in Numbers)
                {
                    foreach (var high in Numbers)
                    {
                        await Expect(
                            await session.EitherOfTwoGroups(name, id, low, high).ToListAsync(),
                            c =>
                                Either(
                                    (name is not null, c.Name == name),
                                    (id is not null, c.Id == id)
                                )
                                && Either(
                                    (low is not null, c.Id < low),
                                    (high is not null, c.Id > high)
                                )
                        );
                    }
                }

                await Expect(
                    await session.EitherWithItsOwnOr(1, id, name).ToListAsync(),
                    c =>
                        c.Id < 3
                        && Either(
                            (id is not null, c.Id == 1 || c.Id == id),
                            (name is not null, c.Name == name)
                        )
                );
            }

            await Expect(
                await session.EitherWithOneAlways(1, 3, name).ToListAsync(),
                c => c.Id < 3 && (c.Id is 1 or 3 || (name is not null && c.Name == name))
            );
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_group_inside_parentheses_and_beside_a_join_keeps_what_is_around_it(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        foreach (var coded in new[] { null, "A", "Z", "none" })
        {
            foreach (var since in new DateOnly?[] { null, new(2026, 2, 1), new(2027, 1, 1) })
            {
                bool Passes(Row o) =>
                    Either(
                        (coded is not null, o.Code == coded),
                        (since is not null, o.Day >= since)
                    );

                var read = await session.EitherInside(2, 2, coded, since).ToListAsync();

                var expected = Customers
                    .Where(c => Of(c).Any(o => o.Quantity >= 2 && Passes(o)))
                    .Take(2)
                    .Select(c =>
                        $"{c.Id} {Of(c).Count(Passes)} {string.Join(",", Of(c).Where(Passes).Select(o => o.Id))}"
                    );

                await Assert
                    .That(Text(read.Select(x => $"{x.Id} {x.N} {string.Join(",", x.Ids)}")))
                    .IsEqualTo(Text(expected));
            }

            foreach (var name in Names)
            {
                var joined = await session.EitherBesideAJoin(coded, name).ToListAsync();

                var expected = Orders
                    .Select(o => (Order: o, Owner: Customers.Single(c => c.Id == o.Customer)))
                    .Where(x =>
                        Either(
                            (coded is not null, x.Order.Code == coded),
                            (name is not null, x.Owner.Name == name)
                        )
                    )
                    .Select(x => $"{x.Order.Id} {x.Owner.Name}");

                await Assert
                    .That(Text(joined.Select(x => $"{x.Id} {x.Name}")))
                    .IsEqualTo(Text(expected));
            }
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Groups_of_rows_are_filtered_by_one_of_several_aggregates(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        foreach (var least in Numbers)
        {
            foreach (var over in Numbers)
            {
                foreach (var total in new decimal?[] { null, 10.2m, 50m })
                {
                    var read = await session.EitherOfGroups(least, total, over).ToListAsync();

                    var expected = Orders
                        .GroupBy(x => x.Code)
                        .Where(g =>
                            Either(
                                (least is not null, g.Count() >= least),
                                (total is not null, g.Sum(x => x.Total) >= total)
                            )
                        )
                        .Select(g =>
                            $"{g.Key} {g.Count(x => Either((over is not null, x.Quantity >= over), (least is not null, x.Id == least)))}"
                        );

                    await Assert
                        .That(Sorted(read.Select(x => $"{x.Code} {x.N}")))
                        .IsEqualTo(Sorted(expected));
                }
            }
        }
    }

    // What isolates a filter from the others is seen in the text alone where no row tells it.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Parentheses_are_there_when_two_filters_are_and_nothing_is_when_none_is(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var log = new RecordedLog();

        await using var factory =
            provider == "postgres"
                ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
                : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

        await using var session = await factory.OpenSessionAsync();

        async Task<string> ConditionsAsync(IAsyncEnumerable<Customer> query)
        {
            log.Clear();
            await query.ToListAsync();
            var sql = log.Entries.Last(x => x.Properties.ContainsKey("Sql")).Sql;
            var from = sql.IndexOf(" WHERE ", StringComparison.Ordinal);

            return from < 0
                ? "none"
                : sql[(from + 7)..sql.IndexOf(" ORDER BY ", StringComparison.Ordinal)]
                    .Replace("\"", string.Empty)
                    .Replace("$", "@")
                    .Replace("?", "@");
        }

        await Assert.That(await ConditionsAsync(session.EitherFilterAlone())).IsEqualTo("none");

        var one = await ConditionsAsync(session.EitherFilterAlone(rank: 1));
        await Assert.That(one).DoesNotContain("(").And.DoesNotContain(" OR ");

        var both = await ConditionsAsync(session.EitherFilterAlone("ada", 1));
        await Assert.That(both).StartsWith("(").And.EndsWith(")").And.Contains(" OR ");

        var fixedOnly = await ConditionsAsync(session.EitherFilter(1));
        await Assert.That(fixedOnly).DoesNotContain(" AND ").And.DoesNotContain("(");

        var second = await ConditionsAsync(session.EitherFilter(1, limit: 1m));
        await Assert.That(second).Contains(" AND ").And.DoesNotContain(" OR ");

        var last = await ConditionsAsync(session.EitherFilter(1, limit: 1m, rank: 1));
        await Assert.That(last).Contains(" AND (").And.Contains(" OR ").And.EndsWith(")");

        var ownOr = await ConditionsAsync(session.EitherWithItsOwnOr(1, 2));
        await Assert.That(ownOr).Contains(" AND (").And.EndsWith(")");

        var ownOrBesideAnother = await ConditionsAsync(session.EitherWithItsOwnOr(1, 2, "ada"));
        await Assert.That(ownOrBesideAnother).Contains(" AND ((").And.Contains(") OR ");
    }

    [Test]
    public async Task A_group_reaches_no_row_of_another_tenant()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await school.SeedAsync();
        await using var session = await school.OpenAsync(IsolatedSchool.North);

        foreach (var name in new[] { null, "pupil 1", "pupil 101" })
        {
            foreach (var credits in new int?[] { null, 0, 5000 })
            {
                var pupils = await session.IsolatedPupilsEither(name, credits).ToListAsync();

                var isRead = Either(
                    (name is not null, name == "pupil 1"),
                    (credits is not null, credits == 0)
                );

                await Assert
                    .That(string.Join(",", pupils.Select(x => x.Id)))
                    .IsEqualTo(isRead ? "1" : "");
            }
        }

        foreach (var low in new int?[] { null, 0, 9 })
        {
            foreach (var high in new int?[] { null, 0, 9 })
            {
                var lessons = await session.IsolatedLessonsEither(low, high).ToListAsync();
                var isRead = Either((low is not null, 8 >= low), (high is not null, 8 < high));

                await Assert
                    .That(string.Join(",", lessons.Select(x => x.Id)))
                    .IsEqualTo(isRead ? "1" : "");
            }
        }
    }

    // A group with nothing given asks for nothing.
    private static bool Either(params (bool IsGiven, bool Holds)[] filters)
    {
        var given = filters.Where(x => x.IsGiven).ToList();

        return given.Count == 0 || given.Any(x => x.Holds);
    }

    private static async Task Expect(IReadOnlyList<Customer> read, Func<Person, bool> isExpected)
    {
        await Assert
            .That(string.Join(",", read.Select(x => x.Id)))
            .IsEqualTo(string.Join(",", Customers.Where(isExpected).Select(x => x.Id)));
    }

    private static async Task<ISession> SeededAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        return session;
    }

    private static IEnumerable<Row> Of(Person customer) =>
        Orders.Where(x => x.Customer == customer.Id);

    private static string Text(IEnumerable<string> rows) => string.Join("|", rows);

    private static string Sorted(IEnumerable<string> rows) =>
        Text(rows.Order(StringComparer.Ordinal));

    private sealed record Person(int Id, string Name, decimal Limit, int? Rank);

    private sealed record Row(
        int Id,
        int Customer,
        decimal Total,
        int Quantity,
        DateOnly Day,
        string? Code
    );
}
