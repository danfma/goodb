using Goodb.Abstractions.Sessions;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Items;
using Goodb.Providers.ConformanceTests.Schema.WrittenFunctions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 103: what a function that is written in GoodbQL gives, on both databases.</summary>
public sealed class WrittenFunctionConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_body_is_one_value_beside_any_operator(string provider)
    {
        await using var database = await SoldAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var sums = await session.Sums();

        await Assert.That(sums.Select(x => x.Net).SequenceEqual([90.5m, 20m, 7m])).IsTrue();
        await Assert.That(sums.Select(x => x.Doubled).SequenceEqual([181m, 40m, 14m])).IsTrue();
        await Assert.That(sums.Select(x => x.Left).SequenceEqual([9.5m, 80m, 93m])).IsTrue();
        await Assert.That(sums.Select(x => x.Taxed).SequenceEqual([99.55m, 30m, 7m])).IsTrue();
        await Assert.That(sums.Select(x => x.Missing).SequenceEqual([false, true, false])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_argument_is_one_value_in_the_body(string provider)
    {
        await using var database = await SoldAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var numbers = await session.Numbers(3);

        // 10 - (count - 3), and (count - 1) - (count - 2).
        await Assert.That(numbers.Select(x => x.Nested).SequenceEqual([8, 9, 6])).IsTrue();
        await Assert.That(numbers.Select(x => x.OfSums).SequenceEqual([1, 1, 1])).IsTrue();

        // A whole number is divided as one: (count + 1) / 2 * 2.
        await Assert.That(numbers.Select(x => x.Halved).SequenceEqual([6, 4, 8])).IsTrue();

        await Assert
            .That(
                numbers
                    .Select(x => x.Label)
                    .SequenceEqual(["one: first", "two: none", "three: none"])
            )
            .IsTrue();

        await Assert.That(numbers.Select(x => x.Size).SequenceEqual([5, 5, 7])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_or_of_a_body_does_not_reach_the_condition_around_it(string provider)
    {
        await using var database = await SoldAsync(provider);
        await using var session = await database.OpenSessionAsync();

        // The first is paid, and the other condition leaves it out.
        await Assert
            .That((await session.PaidOrLarge(10m)).Select(x => x.Id))
            .IsEquivalentTo([2, 3]);

        await Assert.That((await session.PaidOrLarge(50m)).Select(x => x.Id)).IsEquivalentTo([3]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_may_change_is_the_same_wherever_the_body_reads_it(string provider)
    {
        await using var database = await SoldAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var made = await session.MadeIds();

        await Assert.That(made.All(x => x.Same)).IsTrue();
        await Assert.That(made.Select(x => x.Made).Distinct().Count()).IsEqualTo(3);

        // Another one for each row, as a call that is in no function gives.
        var echoed = await session.EchoedIds();

        await Assert.That(echoed.Select(x => x.Made).Distinct().Count()).IsEqualTo(3);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_is_called_without_a_row_and_in_a_mutation(string provider)
    {
        await using var database = await SoldAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var given = await session.OneSum(10m, 4m);
        var missing = await session.OneSum(10m, null);

        await Assert.That(given.Net).IsEqualTo(6m);
        await Assert.That(given.Same).IsTrue();
        await Assert.That(missing.Net).IsEqualTo(10m);

        await session.Settle(1);
        var settled = (await session.Sums())[0];

        await Assert.That(settled.Net).IsEqualTo(90.5m);
        await Assert.That(settled.Missing).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_may_change_is_computed_once_in_every_clause(string provider)
    {
        await using var database = await SoldAsync(provider);
        await using var session = await database.OpenSessionAsync();
        await session.AddBuyer(1, "Ana", 3);
        await session.AddBuyer(2, "X", 1);

        var buyers = await session.Buyers();

        await Assert.That(buyers.Select(x => x.Id).SequenceEqual([3, 2])).IsTrue();

        await Assert
            .That(buyers.Select(x => x.Buyer).SequenceEqual(["ana/ana", "nobody/nobody"]))
            .IsTrue();

        var kept = await session.KeptByWhatChanges();

        await Assert.That(kept.Select(x => x.Id).SequenceEqual([2, 3])).IsTrue();

        var named = await session.NamedOnce();

        await Assert.That(named.Count).IsEqualTo(3);
        await Assert.That(named.All(x => x.Same && x.Made == x.Again)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_argument_has_the_type_of_its_parameter_in_the_body(string provider)
    {
        await using var database = await SoldAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var widened = await session.Widened(7);

        await Assert.That(widened.Select(x => x.Id).SequenceEqual([1, 3])).IsTrue();
        await Assert.That(widened.Select(x => x.Half).SequenceEqual([2.5m, 3.5m])).IsTrue();
        await Assert.That(widened.All(x => x.HalfGiven == 3.5m && x.HalfWritten == 2.5m)).IsTrue();
        await Assert.That(widened.Select(x => x.Decimal).SequenceEqual([5m, 7m])).IsTrue();
        await Assert.That(widened.Select(x => x.Long).SequenceEqual([5L, 7L])).IsTrue();

        await Assert
            .That(
                widened.Select(x => x.Squared).SequenceEqual([250_000_000_000L, 490_000_000_000L])
            )
            .IsTrue();

        await Assert.That(widened.Any(x => x.Either)).IsFalse();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_aggregate_is_given_once_and_what_is_not_read_is_not_computed(
        string provider
    )
    {
        await using var database = await SoldAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var counted = await session.Counted("two", null);

        await Assert.That(counted.Select(x => x.Id).SequenceEqual([1, 3])).IsTrue();
        await Assert.That(counted.Select(x => x.Later).SequenceEqual([4, 0])).IsTrue();
        await Assert.That(counted.Select(x => x.Count).SequenceEqual([5, 7])).IsTrue();
        await Assert.That(counted.Select(x => x.Label).SequenceEqual(["one!", "three!"])).IsTrue();
        await Assert.That(counted.All(x => !x.One && x.Most == "none")).IsTrue();

        var given = await session.Counted("two", 1);

        await Assert.That(given.All(x => x.One && x.Most == "some")).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_may_change_is_another_one_for_each_row_of_a_page(string provider)
    {
        await using var database = await SoldAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var paged = await session.MadeAfterAPage();

        await Assert.That(paged.Select(x => x.Id)).IsEquivalentTo([1, 2]);
        await Assert.That(paged.Select(x => x.Made).Distinct().Count()).IsEqualTo(2);

        var picked = await session.MadeAfterAPick();

        await Assert.That(picked.Select(x => x.Id)).IsEquivalentTo([1, 2, 3]);
        await Assert.That(picked.Select(x => x.Made).Distinct().Count()).IsEqualTo(3);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_is_not_read_leaves_the_row_of_what_is(string provider)
    {
        await using var database = await SaleDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();
        await AddWareAsync(session, 1, "fr");
        await AddWareAsync(session, 2, "de");
        await session.AddWareTitle(10, 1, "en", "Chair");
        await session.AddWareTitle(11, 1, "fr", "Chaise");

        var read = await session.ReadBesideUnread();

        await Assert
            .That(read.Select(x => x.Text).SequenceEqual(["chair/chair", "none/none"]))
            .IsTrue();

        await Assert.That(read.Select(x => x.Language).SequenceEqual(["fr", "de"])).IsTrue();

        var named = await session.ReadBesideUnreadByName();

        await Assert
            .That(named.Select(x => x.Text).SequenceEqual(["chair/chair", "none/none"]))
            .IsTrue();

        await Assert.That(named.Select(x => x.Language).SequenceEqual(["fr", "de"])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_let_that_no_body_reads_is_not_computed(string provider)
    {
        await using var database = await SoldAsync(provider);
        await using var session = await database.OpenSessionAsync();

        var sales = await session.UnreadNames("Y");

        await Assert.That(sales.Select(x => x.Id).SequenceEqual([1, 3])).IsTrue();
        await Assert.That(sales.Select(x => x.Count).SequenceEqual([5, 7])).IsTrue();
        await Assert.That(sales.All(x => x.Once == x.Count && x.Again == x.Count)).IsTrue();
        await Assert.That(sales.Select(x => x.Name).SequenceEqual(["one", "three"])).IsTrue();
        await Assert.That(sales.Select(x => x.Label).SequenceEqual(["one!", "three!"])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_let_that_is_read_twice_is_another_one_for_each_row(string provider)
    {
        await using var database = await SoldAsync(provider);
        await database.CreateCostlyIdAsync();
        await using var session = await database.OpenSessionAsync();

        var rows = await session.ReadTwice();

        await Assert.That(rows.All(x => x.Made == x.Again && x.Made == x.Same)).IsTrue();
        await Assert.That(rows.Select(x => x.Made).Distinct().Count()).IsEqualTo(3);

        var pairs = await session.ReadTwiceOfPairs();

        await Assert.That(pairs.All(x => x.Made == x.Again)).IsTrue();
        await Assert.That(pairs.Select(x => x.Made).Distinct().Count()).IsEqualTo(6);

        var page = await session.ReadTwiceOfAPageOfPairs();

        await Assert.That(page.All(x => x.Made == x.Again)).IsTrue();
        await Assert.That(page.Select(x => x.Made).Distinct().Count()).IsEqualTo(5);

        var groups = await session.ReadTwiceOfGroups();

        await Assert.That(groups.All(x => x.Made == x.Again)).IsTrue();
        await Assert.That(groups.Select(x => x.Made).Distinct().Count()).IsEqualTo(5);

        var inside = (await session.ReadTwiceInside()).SelectMany(x => x.Others).ToList();

        await Assert.That(inside.All(x => x.Made == x.Again)).IsTrue();
        await Assert.That(inside.Select(x => x.Made).Distinct().Count()).IsEqualTo(6);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_that_only_a_reference_tells_apart_have_one_each(string provider)
    {
        await using var database = await SoldAsync(provider);
        await database.CreateCostlyIdAsync();
        await using var session = await database.OpenSessionAsync();
        await session.AddBuyer(1, "first", sale: 1);
        await session.AddBuyer(2, "second", sale: 3);

        var rows = await session.ReadTwiceOfAView();

        await Assert.That(rows.Select(x => x.Buyer).ToHashSet().SetEquals([1, 2, null])).IsTrue();
        await Assert.That(rows.All(x => x.Made == x.Again)).IsTrue();
        await Assert.That(rows.Select(x => x.Made).Distinct().Count()).IsEqualTo(3);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_is_not_read_leaves_a_let_that_is_read_once(string provider)
    {
        await using var database = await SoldAsync(provider);
        await database.CreateCostlyIdAsync();
        await using var session = await database.OpenSessionAsync();

        var rows = await session.ReadOnceAndNamed();

        await Assert.That(rows.Select(x => x.Id).SequenceEqual([1, 3])).IsTrue();
        await Assert.That(rows.Select(x => x.Made).Distinct().Count()).IsEqualTo(2);
    }

    private static async Task AddWareAsync(ISession session, int id, string language) =>
        await session.AddWare(
            id,
            language,
            new DateOnly(2026, 3, 4),
            Guid.NewGuid(),
            new Dictionary<string, string>(),
            new Dictionary<int, decimal>(),
            new Dictionary<Guid, bool>(),
            new Dictionary<DateOnly, DateTime>()
        );

    private static async Task<SaleDatabase> SoldAsync(string provider)
    {
        var database = await SaleDatabase.CreateAsync(provider);
        await using var session = await database.OpenSessionAsync();

        await session.AddSale(1, 100m, 9.5m, 0.1m, 5, "one", "first", true);
        await session.AddSale(2, 20m, null, 0.5m, 4, "two", null, false);
        await session.AddSale(3, 10m, 3m, 0m, 7, "three", null, true);

        return database;
    }

    // SQLite has no function that makes a Uuid, so the application gives it one.
    private sealed class SaleDatabase(ProviderHarness harness, ISessionFactory? registering)
        : IAsyncDisposable
    {
        public static async Task<SaleDatabase> CreateAsync(string provider)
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

            return new SaleDatabase(harness, registering);
        }

        // PostgreSQL is told what it costs, and then plans to keep what it gave for equal rows.
        public Task CreateCostlyIdAsync() =>
            registering is not null
                ? Task.CompletedTask
                : harness.ExecuteAsync(
                    "CREATE FUNCTION written_functions.costly_id() RETURNS uuid LANGUAGE plpgsql "
                        + "VOLATILE COST 100000 AS 'BEGIN RETURN gen_random_uuid(); END'"
                );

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
