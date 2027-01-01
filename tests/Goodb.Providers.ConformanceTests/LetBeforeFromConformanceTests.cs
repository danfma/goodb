using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.NestedLets;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 107: a <c>let</c> before <c>from</c> is one value for the whole query, in parentheses one for each row around
/// them, and a named query that is read more than once has its rows once. Each call of a function gives the next number,
/// so the next one says how many there were. There are four owners, five items and three spots.
/// </summary>
public sealed class LetBeforeFromConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_is_one_value_wherever_it_is_read(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var rows = await session.OneValue();
        await Assert.That(rows.Select(x => x.Id)).IsEquivalentTo([1, 2, 3, 4, 5]);
        await Assert.That(rows.All(x => x.N == 1 && x.OfOwners == 1)).IsTrue();
        await Assert.That(rows.All(x => x.Spots.Count == 3 && x.Spots.All(y => y.N == 1))).IsTrue();
        await AssertCallsAsync(database, session, 1);

        var streamed = new List<long>();

        await foreach (var row in session.Streamed())
        {
            streamed.Add(row.N);
        }

        await Assert.That(streamed).IsEquivalentTo([1L, 1, 1, 1, 1]);
        await AssertCallsAsync(database, session, 1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_nothing_reads_is_not_called(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        await Assert.That((await session.NeverRead()).Count).IsEqualTo(5);
        await AssertCallsAsync(database, session, 0);

        await Assert
            .That((await session.ReadByAConditionThatMayBeLeftOut(null)).Count)
            .IsEqualTo(5);

        await AssertCallsAsync(database, session, 0);

        await Assert.That((await session.ReadByAConditionThatMayBeLeftOut(3)).Count).IsEqualTo(3);
        await AssertCallsAsync(database, session, 1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task One_that_reads_another_calls_each_once(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var rows = await session.OneOfAnother();
        await Assert.That(rows.Select(x => (x.N, x.M)).Distinct().Count()).IsEqualTo(1);
        await Assert.That(rows.All(x => x.Both == 3 && x.N != x.M)).IsTrue();
        await AssertCallsAsync(database, session, 2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_is_read_after_a_group_a_pick_and_in_a_source(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var groups = await session.AfterGroup();
        await Assert.That(groups.Select(x => x.Part)).IsEquivalentTo([3, 3, 4, 5]);
        await Assert.That(groups.All(x => x.N == 1 && x.Total == 15)).IsTrue();
        await AssertCallsAsync(database, session, 1);

        var picked = await session.AfterPageAndPick();
        await Assert.That(picked.Select(x => x.Id)).IsEquivalentTo([1, 3, 4]);
        await Assert.That(picked.All(x => x.N == 1 && x.Again == 1)).IsTrue();
        await AssertCallsAsync(database, session, 1);

        var joined = await session.OfASource();
        await Assert.That(joined.GroupBy(x => x.N).Select(x => x.Count())).IsEquivalentTo([5, 3]);

        await AssertCallsAsync(database, session, 2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_aggregate_of_no_rows_is_zero_or_missing(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var rows = await session.OfNoRows();

        await Assert
            .That(rows.Select(x => (x.CountOf, x.SumOf, x.Most, x.Kept)).Distinct())
            .IsEquivalentTo([(0, 0, (int?)null, 0)]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task In_parentheses_it_is_one_for_each_row_around_them(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var apart = await session.ForEachOwner();
        await Assert.That(apart.All(x => x.Rows.Count == 5)).IsTrue();
        await Assert.That(apart.All(x => x.Rows.All(y => y.N == x.Rows[0].N))).IsTrue();
        await Assert.That(apart.All(x => x.Rows.All(y => y.N == y.Again))).IsTrue();
        await AssertDistinctAsync(apart.Select(x => x.Rows[0].N), 4);
        await AssertCallsAsync(database, session, 4);

        var read = await session.ForEachOwnerThatItReads();
        await Assert.That(read.Sum(x => x.Rows.Count)).IsEqualTo(5);
        await Assert.That(read.All(x => x.Rows.All(y => y.N == x.Rows[0].N))).IsTrue();
        await AssertDistinctAsync(read.Select(x => x.Rows[0].N), 4);
        await AssertCallsAsync(database, session, 4);

        var pairs = await session.ForEachPair();
        await Assert.That(pairs.All(x => x.Rows.All(y => y.N == x.Rows[0].N))).IsTrue();
        await AssertDistinctAsync(pairs.Select(x => x.Rows[0].N), 12);
        await AssertCallsAsync(database, session, 12);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task In_an_aggregate_it_is_one_for_each_row_around_it(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        await Assert
            .That((await session.ForEachOwnerInASum()).Select(x => x.N))
            .IsEquivalentTo([5L, 10, 15, 20]);

        await AssertCallsAsync(database, session, 4);

        await Assert.That((await session.ForEachOwnerKept()).Count).IsEqualTo(3);
        await AssertCallsAsync(database, session, 4);

        var loops = await session.ForEachRowOfTwoLoops();
        await AssertDistinctAsync(loops.SelectMany(x => x.Rows).Select(x => x.N!.Value), 12);
        await AssertCallsAsync(database, session, 12);

        await Assert
            .That((await session.InPlaceInParentheses()).Select(x => x.N))
            .IsEquivalentTo([1, 2, 3, 4]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_rows_of_a_named_query_are_the_same_wherever_it_is_read(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var twice = await session.RowsTwice();
        await Assert.That(twice.Count).IsEqualTo(10);
        await Assert.That(twice.Distinct().Count()).IsEqualTo(5);
        await AssertCallsAsync(database, session, 5);

        var loop = await session.RowsInALoop();
        await Assert.That(loop.Count).IsEqualTo(4);
        await Assert.That(loop.SelectMany(x => x.Rows).Distinct().Count()).IsEqualTo(5);
        await AssertCallsAsync(database, session, 5);

        await Assert.That((await session.RowsReadOnce()).Distinct().Count()).IsEqualTo(5);
        await AssertCallsAsync(database, session, 5);

        var single = await session.RowsWithoutFrom();
        await Assert
            .That(
                single
                    .Rows.Select(x => (x.Id, x.Tag))
                    .ToHashSet()
                    .SetEquals(single.Again.Select(x => (x.Id, x.Tag)))
            )
            .IsTrue();
        await Assert.That((single.Most, single.N)).IsEqualTo((5L, 5));
        await AssertCallsAsync(database, session, 5);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_rows_of_a_named_query_keep_their_order_and_their_shape(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        foreach (var row in await session.RowsOfAPage())
        {
            await Assert.That(row.Rows.Select(x => x.Id).SequenceEqual([5, 4, 3])).IsTrue();
            await Assert
                .That(row.Values.Reverse().SequenceEqual(row.Rows.Select(x => x.Tag)))
                .IsTrue();
        }

        await database.RestartAsync();
        var values = await session.RowsOfOneValue();
        await Assert.That(values.All(x => x.N == 5)).IsTrue();
        await Assert
            .That(values.SelectMany(x => x.Tags).Distinct())
            .IsEquivalentTo([1L, 2, 3, 4, 5]);

        await database.RestartAsync();
        var late = await session.RowsOfAnEntity();
        await Assert.That(late.Select(x => (x.N, x.Ids)).Distinct().Count()).IsEqualTo(1);
        await Assert.That(late[0].N).IsEqualTo(2);
        await AssertCallsAsync(database, session, 5);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_view_has_one_value_for_all_its_rows(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var portions = await session.Portions();
        await Assert.That(portions.Select(x => x.Rest)).IsEquivalentTo([14, 13, 12, 11, 10]);
        await Assert.That(portions.All(x => x.Total == 15)).IsTrue();
        await Assert.That((await session.PortionsOf(2)).Single().Rest).IsEqualTo(13);

        var marked = await session.Marked();
        await Assert.That(marked.Count).IsEqualTo(5);
        await Assert.That(marked.All(x => x.Mark == marked[0].Mark && x.Again == x.Mark)).IsTrue();
        await Assert.That((await session.Marked())[0].Mark).IsNotEqualTo(marked[0].Mark);

        var twice = await session.MarkedTwice();
        await Assert.That(twice.Count).IsEqualTo(10);
        await Assert.That(twice.Select(x => (x.Id, x.Mark)).Distinct().Count()).IsEqualTo(5);

        var within = await session.MarkedWithin();
        await Assert.That(within.Select(x => x.Least).Distinct().Count()).IsEqualTo(4);
        await Assert.That(within.Select(x => x.Most)).IsEquivalentTo([(int?)1, 2, 3, 4]);
    }

    [Test]
    [Arguments("postgres", true)]
    [Arguments("sqlite", false)]
    public async Task A_materialized_view_keeps_its_value_until_a_refresh(
        string provider,
        bool isKept
    )
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        await session.ReadMarkedOnceAgain();
        var first = await session.MarkedOnce();
        var second = await session.MarkedOnce();
        await session.ReadMarkedOnceAgain();
        var third = await session.MarkedOnce();

        await Assert.That(first.Select(x => x.Mark).Distinct().Count()).IsEqualTo(1);
        await Assert.That(second[0].Mark == first[0].Mark).IsEqualTo(isKept);
        await Assert.That(third[0].Mark).IsNotEqualTo(second[0].Mark);
    }

    // Twenty thousand items, of which only those that are asked for are read.
    [Test]
    [Arguments("postgres", "item_pkey", "Aggregate")]
    [Arguments("sqlite", "SEARCH i USING", "MATERIALIZE $last")]
    public async Task A_value_is_computed_once_and_searched_in_an_index(
        string provider,
        string index,
        string computed
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await FillAsync(harness, provider);

        var (rows, plan) = await PlanAsync(harness, provider, x => x.ItemOfTheLastOwner());

        await Assert
            .That(rows.Select(x => (x.Id, x.Last, x.Again)))
            .IsEquivalentTo([(4, (int?)4, (int?)4)]);
        await Assert.That(plan).Contains(index);
        await Assert.That(plan.Split(computed).Length - 1).IsEqualTo(1);
    }

    [Test]
    public async Task A_view_with_a_value_that_reads_rows_is_merged_into_what_reads_it()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await FillAsync(harness, "postgres");

        var (rows, plan) = await PlanAsync(harness, "postgres", x => x.PortionsOfOwners());

        await Assert
            .That(rows.Select(x => (x.Total, x.Rest)))
            .IsEquivalentTo([
                (200010000, 200009999),
                (200010000, 200009998),
                (200010000, 200009997),
                (200010000, 200009996),
            ]);

        await Assert.That(plan).Contains("item_pkey");
        await Assert.That(plan).DoesNotContain("CTE Scan");
    }

    private static async Task FillAsync(ProviderHarness harness, string provider)
    {
        var (owner, item, numbers) =
            provider == "postgres"
                ? ("nested_lets.owner", "nested_lets.item", "generate_series(1, 20000) AS n(i)")
                : (
                    "\"nested_lets.owner\"",
                    "\"nested_lets.item\"",
                    "(WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 20000) SELECT i FROM n)"
                );

        await harness.ExecuteAsync(
            $"INSERT INTO {owner} (id, name) SELECT i, 'a' FROM {numbers} WHERE i <= 4"
        );

        await harness.ExecuteAsync($"INSERT INTO {item} (id, owner_id) SELECT i, 1 FROM {numbers}");

        // SQLite searches by the key without it, and a connection of no session has no collation of a decimal.
        if (provider == "postgres")
        {
            await harness.ExecuteAsync("ANALYZE");
        }
    }

    // The plan of the very statement that the session sent, which binds nothing.
    private static async Task<(IReadOnlyList<T> Rows, string Plan)> PlanAsync<T>(
        ProviderHarness harness,
        string provider,
        Func<ISession, ValueTask<IReadOnlyList<T>>> read
    )
    {
        var log = new RecordedLog();

        await using var factory =
            provider == "postgres"
                ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
                : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

        await using var session = await factory.OpenSessionAsync();
        var rows = await read(session);
        var sent = log.Entries.Last(x => x.Properties.ContainsKey("Sql")).Sql;
        var explain = provider == "postgres" ? "EXPLAIN " : "EXPLAIN QUERY PLAN ";

        return (rows, string.Join('\n', await harness.RowsAsync(explain + sent)));
    }

    private static async Task AssertDistinctAsync(IEnumerable<long> numbers, int count)
    {
        var read = numbers.ToList();

        await Assert.That((read.Count, read.Distinct().Count())).IsEqualTo((count, count));
    }

    // Asks for one more number, and makes the next one the first again.
    private static async Task AssertCallsAsync(
        NumberedDatabase database,
        ISession session,
        int count
    )
    {
        await Assert.That((await session.CallsSoFar()).N - 1).IsEqualTo(count);
        await database.RestartAsync();
    }
}
