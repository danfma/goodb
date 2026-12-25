using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Clock;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// <c>std::now()</c> in a condition and in a computed value (034). On SQLite it is a text, which has to be of the
/// form a parameter is stored as, or rows of the same day would compare wrongly without an error.
/// </summary>
public sealed class NowConformanceTests
{
    // A zone of the session far from UTC and from the zone of the process, which TestTimeZone sets.
    private const string OtherZone = "Asia/Kolkata";

    private static readonly TimeSpan Past = TimeSpan.FromSeconds(-2);

    private static readonly TimeSpan Future = TimeSpan.FromMinutes(2);

    private static readonly string[] ExpectedConditions =
    [
        "expired: 1",
        "expired or due: 1",
        "alive: 2",
        "alive or due: 2",
        "stamped before: 1",
        "now on the left: 1",
        "other than now: 1 2",
    ];

    [Test]
    [Arguments(DateTimeKind.Utc)]
    [Arguments(DateTimeKind.Local)]
    public async Task A_condition_tells_the_rows_before_now_from_those_after(DateTimeKind kind)
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await Seed(session, kind);

            return await Conditions(session);
        });

        await Assert.That(postgres).IsEquivalentTo(ExpectedConditions);
        await Assert.That(sqlite).IsEquivalentTo(ExpectedConditions);
    }

    [Test]
    public async Task A_condition_holds_in_another_time_zone_of_the_session()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        var connectionString = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Timezone = OtherZone,
        }.ConnectionString;

        await using var factory = Provider.PostgreSql.GoodbPostgres.CreateSessionFactory(
            connectionString
        );

        await using var session = await factory.OpenSessionAsync();
        await Seed(session, DateTimeKind.Utc);

        await Assert.That(await Conditions(session)).IsEquivalentTo(ExpectedConditions);
    }

    [Test]
    public async Task A_command_writes_and_removes_by_now()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await Seed(session, DateTimeKind.Utc);
            var start = DateTime.UtcNow.AddSeconds(-1);
            var seen = await session.SeeExpired();
            var afterSee = await Seen(session, start);
            await session.MarkExpired();
            var afterMark = await Seen(session, start);
            await session.Reseen(2, DateTime.UtcNow.Add(Past));
            var afterUpsert = await Seen(session, start);
            var deleted = await session.DeleteExpired();
            var left = await Ids(session.Leases());

            return
            [
                $"see {seen}: {afterSee}",
                $"mark: {afterMark}",
                $"upsert: {afterUpsert}",
                $"delete {deleted}: {left}",
            ];
        });

        string[] expected =
        [
            "see 1: 1=now 2=never",
            "mark: 1=now 2=never",
            "upsert: 1=now 2=never",
            "delete 1: 2",
        ];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Every_now_of_a_statement_is_one_instant()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await using (var transaction = await session.BeginTransactionAsync())
            {
                // Enough rows that the statement outlasts the millisecond that SQLite's clock has.
                for (var id = 1; id <= 5000; id++)
                {
                    await session.AddLease(id, DateTime.UtcNow);
                }

                await transaction.CommitAsync();
            }

            await session.TouchAll();
            var rows = await session.Leases().ToListAsync();
            var instants = rows.SelectMany(x => new[] { x.SeenAt, x.TouchedAt }).Distinct();

            return [instants.Count().ToString(CultureInfo.InvariantCulture)];
        });

        await Assert.That(postgres).IsEquivalentTo(["1"]);
        await Assert.That(sqlite).IsEquivalentTo(["1"]);
    }

    [Test]
    public async Task The_now_of_a_transaction_is_one_instant_on_PostgreSQL_alone()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await Seed(session, DateTimeKind.Utc);
            var alone = await TouchedApart(session);

            await using var transaction = await session.BeginTransactionAsync();
            var together = await TouchedApart(session);
            await transaction.CommitAsync();

            return [$"alone: {alone}", $"in a transaction: {together}"];
        });

        await Assert
            .That(postgres)
            .IsEquivalentTo(["alone: two instants", "in a transaction: one instant"]);

        await Assert
            .That(sqlite)
            .IsEquivalentTo(["alone: two instants", "in a transaction: two instants"]);
    }

    // Row 1 expired a little before now and row 2 expires a little after it.
    private static async Task Seed(ISession session, DateTimeKind kind)
    {
        var now = kind == DateTimeKind.Utc ? DateTime.UtcNow : DateTime.Now;
        await session.AddLease(1, now.Add(Past));
        await session.AddLease(2, now.Add(Future));
    }

    private static async Task<IReadOnlyList<string>> Conditions(ISession session) =>
        [
            $"expired: {await Ids(session.Expired())}",
            $"expired or due: {await Ids(session.ExpiredOrDue())}",
            $"alive: {await Ids(session.Alive())}",
            $"alive or due: {await Ids(session.AliveOrDue())}",
            $"stamped before: {await Ids(session.StampedBefore())}",
            $"now on the left: {await Ids(session.NowOnTheLeft())}",
            $"other than now: {await Ids(session.OtherThanNow())}",
        ];

    private static async Task<string> Ids(IAsyncEnumerable<Lease> leases) =>
        string.Join(' ', (await leases.ToListAsync()).Select(x => x.Id));

    // Whether each row was seen at an instant between the start of the test and this moment.
    private static async Task<string> Seen(ISession session, DateTime start)
    {
        var rows = await session.Leases().ToListAsync();
        var end = DateTime.UtcNow.AddSeconds(1);

        var seen = rows.Select(x =>
            x.SeenAt is not { } at ? $"{x.Id}=never"
            : at >= start && at <= end ? $"{x.Id}=now"
            : $"{x.Id}={at:O}"
        );

        return string.Join(' ', seen);
    }

    // Two statements, far enough apart for either clock to tell them apart.
    private static async Task<string> TouchedApart(ISession session)
    {
        await session.Touch(1);
        await Task.Delay(20);
        await session.Touch(2);

        var rows = await session.Leases().ToListAsync();

        return rows[0].TouchedAt == rows[1].TouchedAt ? "one instant" : "two instants";
    }
}
