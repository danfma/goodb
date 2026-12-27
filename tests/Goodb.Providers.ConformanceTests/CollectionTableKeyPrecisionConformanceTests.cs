using Goodb.Providers.ConformanceTests.Schema.Rack;

namespace Goodb.Providers.ConformanceTests;

// Feature 048: the keys of a map with a table are told apart as the database stores them, to the microsecond.
public sealed class CollectionTableKeyPrecisionConformanceTests
{
    private static readonly DateTime Instant = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Clock = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Unspecified);

    private static readonly TimeOnly Time = new(12, 0);

    [Test]
    [Arguments("postgres", "instants")]
    [Arguments("postgres", "clocks")]
    [Arguments("postgres", "times")]
    [Arguments("sqlite", "instants")]
    [Arguments("sqlite", "clocks")]
    [Arguments("sqlite", "times")]
    public async Task Two_keys_of_one_microsecond_are_refused_before_the_owner_is_written(
        string provider,
        string colliding
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await AddAsync(session, colliding, ticks: 1))
            .Throws<ArgumentException>()
            .WithMessageContaining("Two keys");

        await Assert.That(await session.Diaries().ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_keys_of_two_microseconds_are_two_items(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await AddAsync(session, "all", TimeSpan.TicksPerMicrosecond);

        var diary = (await session.Diaries().ToListAsync()).Single();

        await Assert.That(diary.Instants.Count).IsEqualTo(2);
        await Assert.That(diary.Clocks.Count).IsEqualTo(2);
        await Assert.That(diary.Times.Count).IsEqualTo(2);
    }

    // The maps named by `apart` have a second key, that many ticks after the first.
    private static async Task AddAsync(
        Goodb.Abstractions.Sessions.ISession session,
        string apart,
        long ticks
    )
    {
        var instants = new Dictionary<DateTime, string> { [Instant] = "a" };
        var clocks = new Dictionary<DateTime, string> { [Clock] = "a" };
        var times = new Dictionary<TimeOnly, string> { [Time] = "a" };

        if (apart is "instants" or "all")
        {
            instants.Add(Instant.AddTicks(ticks), "b");
        }

        if (apart is "clocks" or "all")
        {
            clocks.Add(Clock.AddTicks(ticks), "b");
        }

        if (apart is "times" or "all")
        {
            times.Add(new TimeOnly(Time.Ticks + ticks), "b");
        }

        await session.AddDiary(1, instants, clocks, times);
    }
}
