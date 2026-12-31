using Goodb.Abstractions.Sessions;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.NestedLets;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 103: a <c>let</c> of an inner query that is read twice, calls a function of the database and names no row is
/// another value for each row of every loop around it. One that names a row is tied to none, and one that is read once is
/// written where it is read. There are four owners, of two names, five items and three spots.
/// </summary>
public sealed class NestedLetConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_row_of_both_loops_has_its_own(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var apart = (await session.Apart()).SelectMany(x => x.Rows).ToList();
        await Assert.That(apart.All(x => x.N == x.Again)).IsTrue();
        await AssertDistinctAsync(apart.Select(x => x.N), 20);

        await Assert.That((await session.ApartReadOnce()).Sum(x => x.Rows.Count)).IsEqualTo(20);

        var ofInner = (await session.OfTheInnerRow()).SelectMany(x => x.Rows).ToList();
        await Assert.That(ofInner.All(x => x.N == x.Again)).IsTrue();
        await Assert.That(ofInner.Count).IsEqualTo(20);

        var ofOuter = (await session.OfTheOuterRow()).SelectMany(x => x.Rows).ToList();
        await Assert.That(ofOuter.All(x => x.N == x.Again)).IsTrue();
        await Assert.That(ofOuter.Count).IsEqualTo(20);

        await Assert
            .That((await session.OfAReferenceOfTheOuterRow()).Sum(x => x.Rows.Count))
            .IsEqualTo(15);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_reads_the_one_of_its_row(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        // The numbers 1 to 5 are of the first owner that is read, whichever it is.
        var kept = await session.ApartInWhere();

        await Assert
            .That(kept.Select(x => x.Rows.Count).Order().SequenceEqual([0, 5, 5, 5]))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_inner_query_that_reads_the_outer_row_has_its_own(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        await AssertDistinctAsync(
            (await session.OfTheOwner()).SelectMany(x => x.Rows).Select(x => x.N),
            5
        );

        await Assert.That((await session.OfTheOwnerReadOnce()).Sum(x => x.Rows.Count)).IsEqualTo(5);

        await AssertDistinctAsync(
            (await session.OfTheOwnerOfPairs()).SelectMany(x => x.Rows).Select(x => x.N),
            15
        );

        await Assert
            .That((await session.OfTheOwnerOfPairsReadOnce()).Sum(x => x.Rows.Count))
            .IsEqualTo(15);

        await AssertDistinctAsync(
            (await session.Compared()).SelectMany(x => x.Rows).Select(x => x.N),
            20
        );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_that_a_plan_may_judge_early_is_judged_for_each_outer_row(
        string provider
    )
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var single = await session.JudgedBeforeAJoin();
        await Assert
            .That(string.Join(", ", single.Select(x => x.Rows.Count).Order()))
            .IsEqualTo("0, 5, 5, 5");

        await database.RestartAsync();

        // Each owner has the fifteen pairs of an item and a spot.
        var several = await session.JudgedBeforeAJoinOfTheKey();
        await Assert
            .That(string.Join(", ", several.Select(x => x.Rows.Count).Order()))
            .IsEqualTo("0, 15, 15, 15");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_that_reads_a_computed_one_is_of_its_rows(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        await AssertDistinctAsync((await session.OfAValueOfNoRow(0)).Select(x => x.N), 4);

        await Assert
            .That((await session.OfAValueOfTheOutermostRow()).Sum(x => x.Spots.Count))
            .IsEqualTo(12);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_follows_an_inner_group_builds_and_runs(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        await Assert.That((await session.OfAGroupAround()).Sum(x => x.Rows.Count)).IsEqualTo(20);

        await Assert.That((await session.GroupA()).Sum(x => x.Rows.Count)).IsEqualTo(20);
        await Assert.That((await session.GroupB()).Count).IsEqualTo(12);
        await Assert.That((await session.GroupC()).Count).IsEqualTo(4);

        await Assert
            .That((await session.GroupD()).SelectMany(x => x.Rows).All(x => x.M == x.Name))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_row_of_three_loops_has_its_own(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        await AssertDistinctAsync(
            (await session.ThreeLevels()).SelectMany(x => x.Spots).Select(x => x.N),
            12
        );

        await Assert
            .That((await session.ThreeLevelsOfTheMiddle()).Sum(x => x.Spots.Count))
            .IsEqualTo(12);

        var middle = (await session.ThreeLevelsOfTheMiddleAlone())
            .SelectMany(x => x.Spots)
            .ToList();

        await Assert.That(middle.All(x => x.N == x.Again && x.OfItems == 5 * x.N)).IsTrue();
        await AssertDistinctAsync(middle.Select(x => x.N), 12);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_aggregate_is_of_the_values_of_its_row(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        await AssertDistinctAsync((await session.Summed()).Select(x => x.N), 4);
        await Assert.That((await session.SummedReadOnce()).Count).IsEqualTo(4);
        await database.RestartAsync();

        await Assert
            .That((await session.Counted()).Select(x => x.N).Order().SequenceEqual([0, 5, 5, 5]))
            .IsTrue();

        await database.RestartAsync();
        await Assert.That((await session.KeptByLeast()).Count).IsEqualTo(3);
        await database.RestartAsync();

        // The rows are numbered as they are read, so the last one has the largest numbers.
        await Assert
            .That((await session.OrderedByLeast()).Select(x => x.Id).SequenceEqual([4, 3, 2, 1]))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Any_and_all_ask_the_values_of_their_row(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        await Assert.That((await session.KeptByAny()).Count).IsEqualTo(3);
        await database.RestartAsync();
        await Assert.That((await session.KeptByAll()).Count).IsEqualTo(1);
        await database.RestartAsync();
        await Assert.That(await session.RenameByAny()).IsEqualTo(3);
        await database.RestartAsync();
        await Assert.That(await session.RemoveByAny()).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_follows_a_group_a_page_or_a_pick_has_its_own(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var groups = (await session.AfterAGroup()).SelectMany(x => x.Rows).ToList();
        await Assert.That(groups.All(x => x.N == x.Again)).IsTrue();
        await AssertDistinctAsync(groups.Select(x => x.N), 12);

        await Assert
            .That((await session.AfterAGroupOfTheOwner()).Sum(x => x.Rows.Count))
            .IsEqualTo(5);

        await AssertDistinctAsync(
            (await session.AfterAPage()).SelectMany(x => x.Rows).Select(x => x.N),
            12
        );

        await AssertDistinctAsync(
            (await session.AfterAPick()).SelectMany(x => x.Rows).Select(x => x.N),
            16
        );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_tells_the_outer_rows_apart_is_what_they_are(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        await AssertDistinctAsync(
            (await session.OuterPairs()).SelectMany(x => x.Rows).Select(x => x.N),
            60
        );

        await AssertDistinctAsync(
            (await session.OuterSpots()).SelectMany(x => x.Rows).Select(x => x.N),
            15
        );

        await AssertDistinctAsync(
            (await session.OuterGroups()).SelectMany(x => x.Rows).Select(x => x.N),
            20
        );

        await AssertDistinctAsync(
            (await session.OuterComputedGroups()).SelectMany(x => x.Rows).Select(x => x.N),
            15
        );

        await AssertDistinctAsync(
            (await session.OuterPage()).SelectMany(x => x.Rows).Select(x => x.N),
            15
        );

        await AssertDistinctAsync(
            (await session.OuterPick()).SelectMany(x => x.Rows).Select(x => x.N),
            10
        );

        await AssertDistinctAsync(
            (await session.OuterQuery()).SelectMany(x => x.Rows).Select(x => x.N),
            20
        );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_that_is_a_source_or_has_a_name_has_its_own(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var inner = (await session.InnerQuery()).SelectMany(x => x.Rows).ToList();
        await Assert.That(inner.All(x => x.N == x.Again)).IsTrue();
        await AssertDistinctAsync(inner.Select(x => x.N), 20);

        await Assert
            .That((await session.InnerQueryReadOnce()).Sum(x => x.Rows.Count))
            .IsEqualTo(20);

        var named = (await session.Named()).SelectMany(x => x.Rows).ToList();
        await Assert.That(named.All(x => x.N == x.Again)).IsTrue();
        await AssertDistinctAsync(named.Select(x => x.N), 20);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_in_a_join_or_in_a_let_has_its_own(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        // The sums of the twelve pairs are 30, 80, 130 and so on.
        await Assert.That((await session.JoinedBySum()).Count).IsEqualTo(10);

        var held = await session.OfAValueTwice();
        await Assert.That(held.All(x => x.N == x.Again)).IsTrue();
        await AssertDistinctAsync(held.Select(x => x.N), 4);
    }

    // SQLite gives null for the root of a negative number, where PostgreSQL fails; the rows are the same on both.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_let_that_is_read_once_is_computed_only_where_it_is_read(string provider)
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        await session.AddReading(1, 1, -1.0);
        await session.AddReading(2, 1, 4.0);
        using var all = Assert.Multiple();

        var roots = (await session.RootsWhereThereAreSome()).SelectMany(x => x.Rows);

        await Assert
            .That(
                string.Join(", ", roots.Select(x => FormattableString.Invariant($"{x.Id}: {x.R}")))
            )
            .IsEqualTo("1: 0, 2: 2");

        await Assert
            .That((await session.CountedRoots()).Select(x => x.N).SequenceEqual([2, 0, 0, 0]))
            .IsTrue();

        await Assert
            .That((await session.Namesakes()).Select(x => x.Id).SequenceEqual([1, 2, 3, 4]))
            .IsTrue();
    }

    // The next number after a query says how many calls it made: one for each of the five items, and not for each owner.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_let_that_names_its_row_is_not_computed_again_for_each_outer_row(
        string provider
    )
    {
        await using var database = await NumberedDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        using var all = Assert.Multiple();

        var counted = await session.CountedByNumber();
        await Assert.That(counted.Select(x => x.N).SequenceEqual([5, 5, 5, 5])).IsTrue();
        await Assert.That((await session.CallsSoFar()).N - 1).IsEqualTo(5);

        await database.RestartAsync();

        await Assert.That((await session.FirstByNumber()).Count).IsEqualTo(4);
        await Assert.That((await session.CallsSoFar()).N - 1).IsEqualTo(5);
    }

    private static async Task AssertDistinctAsync(IEnumerable<long> numbers, int count)
    {
        var read = numbers.ToList();

        await Assert.That((read.Count, read.Distinct().Count())).IsEqualTo((count, count));
    }

    // Each call of its functions gives the next number.
    private sealed class NumberedDatabase(ProviderHarness harness, ISessionFactory? registering)
        : IAsyncDisposable
    {
        private const string Functions = """
            CREATE SEQUENCE nested_lets.numbers;
            CREATE FUNCTION nested_lets.next_number() RETURNS bigint LANGUAGE plpgsql VOLATILE COST 100000
              AS 'BEGIN RETURN nextval(''nested_lets.numbers''); END';
            CREATE FUNCTION nested_lets.next_after(value integer) RETURNS bigint LANGUAGE plpgsql VOLATILE COST 100000
              AS 'BEGIN RETURN nextval(''nested_lets.numbers''); END';
            CREATE FUNCTION nested_lets.next_named(value text) RETURNS bigint LANGUAGE plpgsql VOLATILE COST 100000
              AS 'BEGIN RETURN nextval(''nested_lets.numbers''); END';
            """;

        private long _last;

        public static async Task<NumberedDatabase> CreateAsync(string provider)
        {
            var harness = await ProviderHarness.CreateAsync(provider);
            NumberedDatabase? made = null;

            var registering =
                provider == "sqlite"
                    ? GoodbSqlite.CreateSessionFactory(
                        harness.ConnectionString,
                        new SqliteOptions
                        {
                            ConfigureConnection = connection =>
                            {
                                connection.CreateFunction("calls_next_number", () => made!.Next());
                                connection.CreateFunction(
                                    "calls_next_after",
                                    (long _) => made!.Next()
                                );
                                connection.CreateFunction(
                                    "calls_next_named",
                                    (string _) => made!.Next()
                                );
                            },
                        }
                    )
                    : null;

            made = new NumberedDatabase(harness, registering);

            if (registering is null)
            {
                await harness.ExecuteAsync(Functions);
            }

            await made.FillAsync();

            return made;
        }

        public ValueTask<ISession> OpenSessionAsync() =>
            (registering ?? harness.Factory).OpenSessionAsync();

        /// <summary>Makes the next number the first one again.</summary>
        public async Task RestartAsync()
        {
            _last = 0;

            if (registering is null)
            {
                await harness.ExecuteAsync("ALTER SEQUENCE nested_lets.numbers RESTART");
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (registering is not null)
            {
                await registering.DisposeAsync();
            }

            await harness.DisposeAsync();
        }

        private long Next() => ++_last;

        private async Task FillAsync()
        {
            await using var session = await OpenSessionAsync();

            foreach (var (id, name) in new[] { (1, "a"), (2, "a"), (3, "b"), (4, "b") })
            {
                await session.AddOwner(id, name);
            }

            foreach (var (id, owner) in new[] { (1, 1), (2, 1), (3, 2), (4, 3), (5, 4) })
            {
                await session.AddItem(id, owner);
            }

            foreach (var (line, place) in new[] { (1, 1), (1, 2), (2, 1) })
            {
                await session.AddSpot(line, place);
            }
        }
    }
}
