using Dormant.FunctionalTests.Domain.Scheduling;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Scheduling;

/// <summary>
/// Multi-entity relationships: navigation in a predicate (filter bookings by their resource's name)
/// and the foreign-key id scalar exposed on the flat entity (<c>Booking.ResourceId</c>).
/// </summary>
public sealed class RelationshipUseCases
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task Bookings_by_resource_name()
    {
        var resourceId = Guid.NewGuid();
        var name = "rel-" + Guid.NewGuid();
        await using (var write = await PostgresFixture.OpenSessionAsync())
        {
            await write.CreateResource(resourceId, name, T0, T0);
            await write.CreateBooking(
                Guid.NewGuid(),
                resourceId,
                PostgresFixture.NextDay(),
                1,
                T0,
                T0.AddHours(1),
                T0,
                T0
            );
            await write.CommitAsync();
        }

        await using var read = await PostgresFixture.OpenSessionAsync();
        var found = new List<Booking>();
        await foreach (var b in read.BookingsByResourceName(name))
        {
            found.Add(b);
        }

        await Assert.That(found.Count).IsEqualTo(1);
        await Assert.That(found[0].ResourceId).IsEqualTo(resourceId);
    }

    [Test]
    public async Task Booking_exposes_resource_id()
    {
        var resourceId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        await using (var write = await PostgresFixture.OpenSessionAsync())
        {
            await write.CreateResource(resourceId, "rel-" + Guid.NewGuid(), T0, T0);
            await write.CreateBooking(
                bookingId,
                resourceId,
                PostgresFixture.NextDay(),
                1,
                T0,
                T0.AddHours(1),
                T0,
                T0
            );
            await write.CommitAsync();
        }

        await using var read = await PostgresFixture.OpenSessionAsync();
        var booking = await read.GetAsync<Booking>(bookingId);
        await Assert.That(booking).IsNotNull();
        await Assert.That(booking!.ResourceId).IsEqualTo(resourceId);
    }
}
