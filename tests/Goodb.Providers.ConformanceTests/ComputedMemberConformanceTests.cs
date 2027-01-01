using Goodb.Abstractions.Sessions;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.ComputedMembers;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 106: what a member that an extension computes of a value gives, on both databases.</summary>
public sealed class ComputedMemberConformanceTests
{
    private static readonly int[] Counts = [7, 1, 4];

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_sum_is_one_value_beside_any_operator(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var rows = await session.OperatorsOfASum();

        await Assert
            .That(
                rows.Select(x =>
                    Written(
                        x.Alone,
                        x.Times,
                        x.TimesRight,
                        x.Less,
                        x.More,
                        x.Divided,
                        x.Dividing,
                        x.Rest,
                        x.Resting,
                        x.Negated,
                        x.Equal,
                        x.Within
                    )
                )
            )
            .IsEquivalentTo(
                Counts.Select(x => OfEveryOperator(x + 2, restBy: 4, hundred: 100, 9, 3))
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_difference_is_one_value_beside_any_operator(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var rows = await session.OperatorsOfADifference();

        await Assert
            .That(
                rows.Select(x =>
                    Written(
                        x.Alone,
                        x.Times,
                        x.TimesRight,
                        x.Less,
                        x.More,
                        x.Divided,
                        x.Dividing,
                        x.Rest,
                        x.Resting,
                        x.Negated,
                        x.Equal,
                        x.Within
                    )
                )
            )
            .IsEquivalentTo(
                Counts.Select(x => OfEveryOperator(10 - x, restBy: 4, hundred: 100, 3, 9))
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_choice_is_one_value_beside_any_operator(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var rows = await session.OperatorsOfAChoice();

        await Assert
            .That(
                rows.Select(x =>
                    Written(
                        x.Alone,
                        x.Times,
                        x.TimesRight,
                        x.Less,
                        x.More,
                        x.Divided,
                        x.Dividing,
                        x.Rest,
                        x.Resting,
                        x.Negated,
                        x.Equal,
                        x.Within
                    )
                )
            )
            .IsEquivalentTo(
                Counts.Select(x => OfEveryOperator(x > 5 ? 1 : 2, restBy: 2, hundred: 101, 1, 9))
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_is_one_value_beside_any_operator(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var rows = await session.OperatorsOfACondition();

        await Assert.That(rows.Select(x => x.Alone).SequenceEqual([true, true, false])).IsTrue();
        await Assert.That(rows.All(x => x.Negated == !x.Alone && x.Within == x.Alone)).IsTrue();
        await Assert.That(rows.Select(x => x.Both).SequenceEqual([false, true, false])).IsTrue();
        await Assert.That(rows.Select(x => x.Either).SequenceEqual([true, true, false])).IsTrue();
        await Assert.That(rows.Select(x => x.Equal).SequenceEqual([false, true, true])).IsTrue();
        await Assert.That(rows.Select(x => x.Chosen).SequenceEqual(["yes", "yes", "no"])).IsTrue();
        await Assert.That(rows.Select(x => x.Missing).SequenceEqual([false, true, false])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_reads_others_and_a_scalar_has_those_of_its_base(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var rows = await session.TextsAndChains();

        await Assert
            .That(rows.Select(x => x.Halved).SequenceEqual(Counts.Select(x => (x + 1) / 2 * 2)))
            .IsTrue();

        await Assert
            .That(rows.Select(x => x.Chained).SequenceEqual(Counts.Select(x => 100 - (8 - 2 * x))))
            .IsTrue();

        await Assert.That(rows[0].Region).IsEqualTo("in N1-region!");

        await Assert
            .That(rows.Select(x => x.Presence).SequenceEqual(["some", "empty", "some"]))
            .IsTrue();

        await Assert.That(rows.Select(x => x.Quarter).SequenceEqual([1, 4, 2])).IsTrue();
        await Assert.That(rows.All(x => x.Quarter == x.ByHand)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_of_a_missing_value_is_missing(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var rows = await session.MissingValues();

        await Assert.That(rows.Select(x => x.Sum).SequenceEqual([5, null, 11])).IsTrue();
        await Assert.That(rows.Select(x => x.Size).SequenceEqual([2, null, 1])).IsTrue();
        await Assert.That(rows.Select(x => x.Either).SequenceEqual([false, null, true])).IsTrue();
        await Assert.That(rows.Select(x => x.Quarter).SequenceEqual([3, null, null])).IsTrue();

        await Assert
            .That(rows.Select(x => x.Presence).SequenceEqual(["some", null, "empty"]))
            .IsTrue();

        await Assert.That(rows.Select(x => x.Nowhere).SequenceEqual([false, null, false])).IsTrue();
        await Assert.That(rows.Select(x => x.Anywhere).SequenceEqual([true, null, true])).IsTrue();
        await Assert.That(rows.Select(x => x.Odd).SequenceEqual([true, null, false])).IsTrue();
        await Assert.That(rows[1].Quoted).IsNull();

        await Assert.That(rows.Select(x => x.OrZero).SequenceEqual([2, 0, 1])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_is_read_in_every_clause_and_of_a_parameter(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        // The quarter of the third, and the first, which closes its own.
        var found = await session.InClauses(new DateOnly(2020, 4, 1));

        await Assert.That(found.Select(x => x.Id).SequenceEqual([1, 3])).IsTrue();
        await Assert.That(found.Select(x => x.Quarter).SequenceEqual([1, 2])).IsTrue();

        var groups = await session.ByQuarter();

        await Assert.That(groups.Select(x => x.Quarter).SequenceEqual([1, 2, 4])).IsTrue();
        await Assert.That(groups.Select(x => x.Total).SequenceEqual([9, 6, 3])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_is_read_in_a_mutation(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        await session.Raise(1);
        var raised = (await session.MissingValues())[0];

        // (7 + 2) * 2, and 2 more where it is read.
        await Assert.That(raised.Sum).IsEqualTo(20);
        await Assert.That((await session.OperatorsOfASum())[0].Alone).IsEqualTo(5);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_may_change_is_computed_once(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        await Assert.That((await session.MadeOnce()).All(x => x.Same)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_literal_of_a_body_is_the_value_that_it_says(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var rows = await session.LiteralsOfEveryType(10m, 9);
        var first = rows[0];

        await Assert.That(rows.Select(x => x.Less).SequenceEqual([24, 12, 18])).IsTrue();
        await Assert.That(rows.Select(x => x.Twice).SequenceEqual([65, 95, 80])).IsTrue();
        await Assert.That(rows.Select(x => x.FromIt).SequenceEqual([112, 106, 109])).IsTrue();
        await Assert.That(rows.All(x => x.One == 1 && x.OfALiteral == 17)).IsTrue();
        await Assert.That(first.Over).IsEqualTo(3_000_000_007L);
        await Assert.That(rows.Select(x => x.Late).SequenceEqual([false, true, true])).IsTrue();
        await Assert.That(first.Quoted).IsEqualTo("it's \"N1'; --");
        await Assert.That(rows.Select(x => x.Odd).SequenceEqual([true, false, true])).IsTrue();
        await Assert.That(rows.Select(x => x.Letters).SequenceEqual(["N1", "none", "N3"])).IsTrue();
        await Assert.That(first.Taxed).IsEqualTo(22.1m);
        await Assert.That(first.Halved).IsEqualTo(4L);
        await Assert.That(rows.Select(x => x.Halves).SequenceEqual([6m, 3m, 4.5m])).IsTrue();
        await Assert.That(rows.Select(x => x.Next).SequenceEqual([2, 1, 3])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_is_read_around_pages_and_groups(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        // A body that reads nothing of its value is no constant alone, which would be the position of a column: the id.
        await Assert
            .That((await session.OrderedByAConstant()).Select(x => x.Id).SequenceEqual([1, 3, 2]))
            .IsTrue();

        var page = await session.AfterAPage();

        await Assert.That(page.Select(x => x.Id).SequenceEqual([1])).IsTrue();

        var groups = await session.OfAGroup();

        await Assert.That(groups.Select(x => x.Quarter).SequenceEqual([1, 2, 4])).IsTrue();
        await Assert.That(groups.Select(x => x.Large).SequenceEqual([true, false, false])).IsTrue();
        await Assert.That(groups.Select(x => x.Gaps).SequenceEqual([4, 7, 10])).IsTrue();
        await Assert.That(groups.Select(x => x.Late).SequenceEqual([0, 1, 1])).IsTrue();

        var chained = await session.ChainedAfterMissing();

        await Assert.That(chained.Select(x => x.Id).SequenceEqual([1, 2])).IsTrue();
        await Assert.That(chained.Select(x => x.Size).SequenceEqual([2, null])).IsTrue();
        await Assert.That(chained.Select(x => x.Twice).SequenceEqual([7, null])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_that_are_read_twice_are_the_same_where_a_member_calls_the_database(
        string provider
    )
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var twice = await session.MarkedTwice();
        await Assert.That(twice.Count).IsEqualTo(2 * Counts.Length);

        await Assert
            .That(twice.Select(x => (x.Id, x.Mark)).Distinct().Count())
            .IsEqualTo(Counts.Length);

        var through = await session.MarkedTwiceThroughAnother();
        await Assert.That(through.Count).IsEqualTo(2 * Counts.Length);

        await Assert
            .That(through.Select(x => (x.Id, x.Mark)).Distinct().Count())
            .IsEqualTo(Counts.Length);

        var each = await session.MarkedForEachRow();
        await Assert.That(each.Select(x => x.Most)).IsEquivalentTo(each.Select(x => x.Again));
        await Assert.That(each.Select(x => x.Most).Distinct().Count()).IsEqualTo(Counts.Length);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_that_are_read_twice_are_read_in_each_place_where_a_member_is_pure(
        string provider
    )
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var sized = await session.SizedTwice();

        await Assert
            .That(sized.Select(x => (x.Size, x.Square, x.ByCall)))
            .IsEquivalentTo([(2, 4, 2), (2, 4, 2), (4, 16, 4), (4, 16, 4), (1, 1, 1), (1, 1, 1)]);

        var marked = await session.MarkedInEachPlace();

        await Assert
            .That(marked.Select(x => (x.Id, x.Mark)).Distinct().Count())
            .IsEqualTo(2 * Counts.Length);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_let_of_a_query_that_a_member_reads_twice_is_one_value(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        // The counts 7, 1 and 4 have 3, 1 and 2 of them that are not larger.
        var rows = await session.SquaredInAQuery();

        await Assert.That(rows.Count).IsEqualTo(Counts.Length);
        await Assert.That(rows.All(x => x.Total == 14 && x.ByCall == 14)).IsTrue();

        await Assert
            .That(rows.All(x => x.Rows.Select(y => y.Square).SequenceEqual([9, 1, 4])))
            .IsTrue();

        var marked = await session.MarkedAfterAnother();

        await Assert.That(marked.Count).IsEqualTo(2 * Counts.Length);

        await Assert
            .That(marked.Select(x => (x.Id, x.Mark)).Distinct().Count())
            .IsEqualTo(Counts.Length);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_instant_of_a_missing_day_is_missing(string provider)
    {
        await using var database = await ReadAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var rows = await session.StartsOfDays();

        await Assert.That(rows.All(x => x.Starts == x.ByHand)).IsTrue();
        await Assert.That(rows.Select(x => x.OfDue is null)).IsEquivalentTo([false, true, true]);

        await Assert
            .That(rows[0].OfDue)
            .IsEqualTo(new DateTime(2026, 7, 1, 3, 0, 0, DateTimeKind.Utc));
    }

    private static async Task<ReadingDatabase> ReadAsync(string provider)
    {
        var database = await ReadingDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();

        await session.AddReading(
            1,
            7,
            3,
            new DateOnly(2026, 3, 31),
            new DateOnly(2026, 7, 1),
            "first",
            "N1",
            false
        );

        await session.AddReading(2, 1, null, new DateOnly(2026, 10, 1), null, null, "", true);
        await session.AddReading(3, 4, 9, new DateOnly(2026, 5, 2), null, "", "N3", false);

        return database;
    }

    private static string OfEveryOperator(
        int value,
        int restBy,
        int hundred,
        int sought,
        int other
    ) =>
        Written(
            value,
            value * 3,
            3 * value,
            100 - value,
            value + 1,
            value / 2,
            100 / value,
            value % restBy,
            hundred % value,
            -value,
            value == sought,
            value == sought || value == other
        );

    private static string Written(params object[] values) => string.Join(" ", values);

    // SQLite has no function that makes a Uuid, so the application gives it one.
    private sealed class ReadingDatabase(ProviderHarness harness, ISessionFactory? registering)
        : IAsyncDisposable
    {
        public static async Task<ReadingDatabase> CreateAsync(string provider)
        {
            var harness = await ProviderHarness.CreateAsync(provider);

            var registering =
                provider == "sqlite"
                    ? GoodbSqlite.CreateSessionFactory(
                        harness.ConnectionString,
                        new SqliteOptions
                        {
                            ConfigureConnection = connection =>
                                connection.CreateFunction(
                                    "calls_new_id",
                                    () => Guid.NewGuid().ToString("D").ToUpperInvariant()
                                ),
                        }
                    )
                    : null;

            return new ReadingDatabase(harness, registering);
        }

        public ValueTask<ISession> OpenSessionAsync() =>
            (registering ?? harness.Factory).OpenSessionAsync();

        public async ValueTask DisposeAsync()
        {
            if (registering is not null)
            {
                await registering.DisposeAsync();
            }

            await harness.DisposeAsync();
        }
    }
}
