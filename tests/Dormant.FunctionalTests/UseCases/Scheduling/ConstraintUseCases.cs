using Dormant.FunctionalTests.Domain.Scheduling;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Scheduling;

/// <summary>
/// Feature 012 entity-level + multi-member constraints proven enforced: the multi-member
/// <c>unique on (day, slot)</c> and the entity-level <c>check (start_at &lt;= end_at)</c>.
/// Distinct <c>day</c> values per test keep the global <c>(day, slot)</c> unique space isolated
/// across the parallel suite.
/// </summary>
public sealed class ConstraintUseCases
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task Double_booking_same_slot_is_rejected()
    {
        var resourceId = Guid.NewGuid();
        await using (var setup = await PostgresFixture.OpenSessionAsync())
        {
            await setup.CreateResource(resourceId, "con-" + Guid.NewGuid(), T0, T0);
            await setup.CreateBooking(
                Guid.NewGuid(),
                resourceId,
                201,
                5,
                T0,
                T0.AddHours(1),
                T0,
                T0
            );
            await setup.CommitAsync();
        }

        await using var session = await PostgresFixture.OpenSessionAsync();
        var rejected = await PostgresFixture.Throws(async () =>
        {
            // Second booking on the same (day, slot) violates unique on (day, slot).
            await session.CreateBooking(
                Guid.NewGuid(),
                resourceId,
                201,
                5,
                T0,
                T0.AddHours(1),
                T0,
                T0
            );
            await session.CommitAsync();
        });

        await Assert.That(rejected).IsTrue();
    }

    [Test]
    public async Task Inverted_interval_is_rejected()
    {
        var resourceId = Guid.NewGuid();
        await using (var setup = await PostgresFixture.OpenSessionAsync())
        {
            await setup.CreateResource(resourceId, "con-" + Guid.NewGuid(), T0, T0);
            await setup.CommitAsync();
        }

        await using var session = await PostgresFixture.OpenSessionAsync();
        var rejected = await PostgresFixture.Throws(async () =>
        {
            // Entity-level check (start_at <= end_at) → inverted interval rejected.
            await session.CreateBooking(
                Guid.NewGuid(),
                resourceId,
                202,
                1,
                T0.AddHours(2),
                T0,
                T0,
                T0
            );
            await session.CommitAsync();
        });

        await Assert.That(rejected).IsTrue();
    }
}
