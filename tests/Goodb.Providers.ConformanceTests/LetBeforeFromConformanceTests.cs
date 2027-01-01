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
    public async Task In_a_loop_each_row_around_has_rows_of_its_own_the_same_in_both_places(
        string provider
    )
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var apart = await session.TaggedForEachOwner();
        await Assert.That(apart.All(x => x.N == 5)).IsTrue();

        await AssertSameAsync(
            apart.Select(x => (x.Rows.Select(y => y.Tag), x.Again.Select(y => y.Tag)))
        );

        await AssertDistinctAsync(apart.SelectMany(x => x.Rows).Select(x => x.Tag), 20);
        await AssertCallsAsync(database, session, 20);

        var read = await session.TaggedOfEachOwner();
        await Assert.That(read.Select(x => x.Rows.Count)).IsEquivalentTo([2, 1, 1, 1]);

        await AssertSameAsync(
            read.Select(x => (x.Rows.Select(y => y.Tag), x.Again.Select(y => y.Tag)))
        );

        await Assert.That(read.All(x => x.Most == x.Again[0].Tag)).IsTrue();
        await AssertDistinctAsync(read.SelectMany(x => x.Rows).Select(x => x.Tag), 5);
        await AssertCallsAsync(database, session, 5);

        var paged = await session.TaggedPageOfEachOwner();
        await Assert.That(paged.All(x => x.Rows.Select(y => y.Id).SequenceEqual([5, 4]))).IsTrue();
        await Assert.That(paged.All(x => x.Again.Select(y => y.Id).SequenceEqual([5, 4]))).IsTrue();

        await AssertSameAsync(
            paged.Select(x => (x.Rows.Select(y => y.Tag), x.Again.Select(y => y.Tag)))
        );

        await AssertDistinctAsync(paged.SelectMany(x => x.Rows).Select(x => x.Tag), 8);
        await database.RestartAsync();

        var after = await session.TaggedAfterAPage();

        await AssertSameAsync(
            after.Select(x => (x.Rows.Select(y => y.Tag), x.Again.Select(y => y.Tag)))
        );

        await AssertDistinctAsync(after.SelectMany(x => x.Rows).Select(x => x.Tag), 15);
        await AssertCallsAsync(database, session, 15);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task In_a_loop_rows_of_groups_and_of_several_queries_are_held_too(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var groups = await session.TaggedGroupsOfEachOwner();

        await AssertSameAsync(
            groups.Select(x => (x.Rows.Select(y => y.Tag), x.Again.Select(y => y.Tag)))
        );

        await AssertDistinctAsync(groups.SelectMany(x => x.Rows).Select(x => x.Tag), 16);
        await AssertCallsAsync(database, session, 16);

        var sources = await session.TaggedSourcesOfEachOwner();

        await AssertSameAsync(
            sources.Select(x => (x.Rows.Select(y => y.Tag), x.Again.Select(y => y.Tag)))
        );

        await AssertDistinctAsync(sources.SelectMany(x => x.Rows).Select(x => x.Tag), 32);
        await AssertCallsAsync(database, session, 32);

        var counted = await session.TaggedBeforeFromInParentheses();
        await Assert.That(counted.All(x => x.N == 10)).IsTrue();
        await AssertCallsAsync(database, session, 20);

        var loops = (await session.TaggedForEachRowOfTwoLoops()).SelectMany(x => x.Spots).ToList();

        await Assert.That(loops.All(x => x.N == 5 && x.Least == x.Again)).IsTrue();
        await AssertDistinctAsync(loops.Select(x => x.Least!.Value), 12);
        await AssertCallsAsync(database, session, 60);

        // The rows of one owner are dropped, and no number that is left out comes back.
        var kept = await session.KeptByTags();
        await Assert.That(kept.Count).IsEqualTo(3);
        await Assert.That(kept.All(x => x.N == 5 && x.Most > 5)).IsTrue();
        await AssertCallsAsync(database, session, 20);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_is_held_is_read_as_it_was(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();
        await AddKeptAsync(session);

        var kept = await session.Kept();
        await Assert.That(kept.Count).IsEqualTo(3);

        foreach (var row in await session.KeptOfEachOwner())
        {
            await Assert.That(row.N).IsEqualTo(3);
            await Assert.That(row.Rows.Select(Text).SequenceEqual(kept.Select(Text))).IsTrue();
        }

        foreach (var row in await session.KeptForTheQuery())
        {
            await Assert.That(row.N).IsEqualTo(3);
            await Assert.That(row.Rows.Select(Text).SequenceEqual(kept.Select(Text))).IsTrue();
        }

        // The record of each query is another one, and the text of a list does not say what it has.
        static string Text(object row) =>
            System.Text.Json.JsonSerializer.Serialize(row, row.GetType());
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_decimal_that_is_held_is_compared_and_divided_as_a_number(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();
        await AddKeptAsync(session);

        var shares = await session.Shares();
        await Assert.That(shares.Select(x => x.Id).SequenceEqual([1, 2, 3])).IsTrue();
        await Assert.That(shares.All(x => x.Total == 120m && x.Most == 100.5m)).IsTrue();
        await Assert.That(Math.Round(shares[2].Share, 6)).IsEqualTo(0.8375m);

        await Assert
            .That(shares.Select(x => x.IsMost).SequenceEqual([false, false, true]))
            .IsTrue();

        await Assert
            .That(shares.Select(x => x.IsUnder).SequenceEqual([true, true, false]))
            .IsTrue();

        foreach (var row in await session.AmountsInOrder())
        {
            await Assert.That(row.Amounts.SequenceEqual([9.5m, 10m, 100.5m])).IsTrue();
            await Assert.That((row.Under, row.Most)).IsEqualTo((1, (decimal?)100.5m));
        }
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

    // Two items have one owner, so the key of the order leaves them equal.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Distinct_rows_that_are_held_are_whole_in_every_place(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var rows = await session.DistinctRowsTwice();
        var first = rows[0].Rows.Select(x => (x.Owner, x.Tag)).ToList();

        await Assert.That(first.Select(x => x.Owner).SequenceEqual([1, 1, 2, 3, 4])).IsTrue();

        await Assert
            .That(rows.All(x => x.Rows.Select(y => (y.Owner, y.Tag)).SequenceEqual(first)))
            .IsTrue();

        await Assert
            .That(rows.All(x => x.Again.Select(y => (y.Owner, y.Tag)).SequenceEqual(first)))
            .IsTrue();

        await AssertCallsAsync(database, session, 5);
    }

    // What is before the 'from' has none of the rows that are locked.
    [Test]
    public async Task The_rows_are_locked_when_an_aggregate_is_before_them()
    {
        await using var database = await NumberedDatabase.CreateAsync("postgres");
        await using var session = await database.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        var rows = await session.LockedUnderTheMost();

        await Assert
            .That(rows.Select(x => (x.Id, x.N)))
            .IsEquivalentTo([(1, 1L), (2, 1), (3, 1), (4, 1)]);
    }

    // The query reaches its rows through a reference of the row around.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_that_a_reference_of_the_row_around_leads_to_are_held(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var rows = await session.TaggedOfTheOwnerOfEachItem();

        await Assert
            .That(rows.Select(x => (x.Id, x.Rows.Count, x.N, x.Name)))
            .IsEquivalentTo([
                (1, 2, 2, "a"),
                (2, 2, 2, "a"),
                (3, 1, 1, "a"),
                (4, 1, 1, "b"),
                (5, 1, 1, "b"),
            ]);

        await AssertDistinctAsync(rows.SelectMany(x => x.Rows).Select(x => x.Tag), 7);
        await AssertCallsAsync(database, session, 7);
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

    private static async Task AddKeptAsync(ISession session)
    {
        var at = new DateTime(2026, 3, 1, 10, 20, 30, 123, DateTimeKind.Utc).AddTicks(4560);
        var day = new DateOnly(2026, 3, 1);
        var key = Guid.Parse("0191f0a0-0000-7000-8000-00000000abcd");
        var note = "a \"b\" \\ é\n";
        var raw = "{\"a\": [1, \"x\"]}";

        await session.AddKept(
            1,
            9.5m,
            0.1 + 0.2,
            at,
            day,
            key,
            null,
            true,
            long.MaxValue,
            raw,
            [3, 1]
        );

        await session.AddKept(2, 10m, 1.0 / 3, at, day, key, note, false, long.MinValue, null, []);

        await session.AddKept(3, 100.5m, double.MaxValue, at, day, key, "", true, 0, "null", [7]);
    }

    // Each row has the same tags in both places, in whatever order.
    private static async Task AssertSameAsync(
        IEnumerable<(IEnumerable<long> First, IEnumerable<long> Second)> places
    ) =>
        await Assert
            .That(places.All(x => x.First.Order().SequenceEqual(x.Second.Order())))
            .IsTrue();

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
