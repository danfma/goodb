using Dormant.FunctionalTests.Domain.Scheduling;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Scheduling;

/// <summary>
/// Feature 009 shaped reads over the scheduling domain: a to-one shape (booking → its resource), and
/// two to-many shapes resolved via backlink reverse navigation (resource → its bookings; booking →
/// its participants), each materialized in a single round-trip.
/// </summary>
public sealed class ShapedReadUseCases
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task Booking_card_includes_resource()
    {
        await using var session = await PostgresFixture.OpenSessionAsync();
        var resourceId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        var name = "card-" + Guid.NewGuid();
        await session.CreateResource(resourceId, name, T0, T0);
        await session.CreateBooking(bookingId, resourceId, 301, 7, T0, T0.AddHours(1), T0, T0);
        await session.CommitAsync();

        BookingCardResult? card = null;
        await foreach (var row in session.BookingCard(bookingId))
        {
            card = row;
        }

        await Assert.That(card).IsNotNull();
        await Assert.That(card!.Slot).IsEqualTo(7);
        await Assert.That(card.Resource.Name).IsEqualTo(name); // nested to-one shape
    }

    [Test]
    public async Task Resource_schedule_includes_bookings()
    {
        await using var session = await PostgresFixture.OpenSessionAsync();
        var resourceId = Guid.NewGuid();
        await session.CreateResource(resourceId, "sched-" + Guid.NewGuid(), T0, T0);
        await session.CreateBooking(Guid.NewGuid(), resourceId, 302, 1, T0, T0.AddHours(1), T0, T0);
        await session.CreateBooking(Guid.NewGuid(), resourceId, 302, 2, T0, T0.AddHours(1), T0, T0);
        await session.CommitAsync();

        ResourceScheduleResult? schedule = null;
        await foreach (var row in session.ResourceSchedule(resourceId))
        {
            schedule = row;
        }

        await Assert.That(schedule).IsNotNull();
        await Assert.That(schedule!.Bookings.Count).IsEqualTo(2); // to-many via backlink
        // Assert the nested values, not just cardinality, so a wrong-join / duplicate-row bug is caught.
        await Assert
            .That(schedule.Bookings.Select(b => b.Slot).OrderBy(s => s))
            .IsEquivalentTo([1, 2]);
        await Assert.That(schedule.Bookings.All(b => b.Day == 302)).IsTrue();
    }

    [Test]
    public async Task Booking_participants_includes_participants()
    {
        await using var session = await PostgresFixture.OpenSessionAsync();
        var resourceId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        await session.CreateResource(resourceId, "part-" + Guid.NewGuid(), T0, T0);
        await session.CreateBooking(bookingId, resourceId, 303, 1, T0, T0.AddHours(1), T0, T0);
        await session.AddParticipant(Guid.NewGuid(), bookingId, "Ada");
        await session.AddParticipant(Guid.NewGuid(), bookingId, "Linus");
        await session.CommitAsync();

        BookingParticipantsResult? row = null;
        await foreach (var r in session.BookingParticipants(bookingId))
        {
            row = r;
        }

        await Assert.That(row).IsNotNull();
        await Assert.That(row!.Participants.Count).IsEqualTo(2); // to-many via backlink
        // Assert identity, not just count, so a wrong backlink/join returning 2 unrelated rows fails.
        await Assert
            .That(row.Participants.Select(p => p.Name).OrderBy(n => n))
            .IsEquivalentTo(["Ada", "Linus"]);
    }
}
