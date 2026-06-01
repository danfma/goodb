using Dormant.FunctionalTests.Domain.Scheduling;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Scheduling;

/// <summary>
/// Feature 009 shaped reads over the scheduling domain: a to-one shape (booking → its resource), and
/// two to-many shapes resolved via backlink reverse navigation (resource → its bookings; booking →
/// its participants), each materialized in a single round-trip. Writes commit in their own session;
/// each shaped read runs in a fresh session. Every test asserts exactly one parent row plus the
/// parent's own fields (not just nested cardinality) so a wrong-join/duplicate bug fails.
/// </summary>
public sealed class ShapedReadUseCases
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task Booking_card_includes_resource()
    {
        var resourceId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        var name = "card-" + Guid.NewGuid();
        await using (var write = await PostgresFixture.OpenSessionAsync())
        {
            await write.CreateResource(resourceId, name, T0, T0);
            await write.CreateBooking(
                bookingId,
                resourceId,
                PostgresFixture.NextDay(),
                7,
                T0,
                T0.AddHours(1),
                T0,
                T0
            );
            await write.CommitAsync();
        }

        await using var read = await PostgresFixture.OpenSessionAsync();
        var rows = new List<BookingCardResult>();
        await foreach (var row in read.BookingCard(bookingId))
        {
            rows.Add(row);
        }

        await Assert.That(rows.Count).IsEqualTo(1);
        await Assert.That(rows[0].Slot).IsEqualTo(7);
        await Assert.That(rows[0].Resource.Name).IsEqualTo(name); // nested to-one shape
    }

    [Test]
    public async Task Resource_schedule_includes_bookings()
    {
        var resourceId = Guid.NewGuid();
        var name = "sched-" + Guid.NewGuid();
        var day = PostgresFixture.NextDay();
        await using (var write = await PostgresFixture.OpenSessionAsync())
        {
            await write.CreateResource(resourceId, name, T0, T0);
            await write.CreateBooking(
                Guid.NewGuid(),
                resourceId,
                day,
                1,
                T0,
                T0.AddHours(1),
                T0,
                T0
            );
            await write.CreateBooking(
                Guid.NewGuid(),
                resourceId,
                day,
                2,
                T0,
                T0.AddHours(1),
                T0,
                T0
            );
            await write.CommitAsync();
        }

        await using var read = await PostgresFixture.OpenSessionAsync();
        var rows = new List<ResourceScheduleResult>();
        await foreach (var row in read.ResourceSchedule(resourceId))
        {
            rows.Add(row);
        }

        await Assert.That(rows.Count).IsEqualTo(1); // exactly one parent row
        var schedule = rows[0];
        await Assert.That(schedule.Name).IsEqualTo(name); // correct parent
        await Assert.That(schedule.Bookings.Count).IsEqualTo(2); // to-many via backlink
        // Assert the nested values, not just cardinality, so a wrong-join / duplicate-row bug is caught.
        await Assert
            .That(schedule.Bookings.Select(b => b.Slot).OrderBy(s => s))
            .IsEquivalentTo([1, 2]);
        await Assert.That(schedule.Bookings.All(b => b.Day == day)).IsTrue();
    }

    [Test]
    public async Task Booking_participants_includes_participants()
    {
        var resourceId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        await using (var write = await PostgresFixture.OpenSessionAsync())
        {
            await write.CreateResource(resourceId, "part-" + Guid.NewGuid(), T0, T0);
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
            await write.AddParticipant(Guid.NewGuid(), bookingId, "Ada");
            await write.AddParticipant(Guid.NewGuid(), bookingId, "Linus");
            await write.CommitAsync();
        }

        await using var read = await PostgresFixture.OpenSessionAsync();
        var rows = new List<BookingParticipantsResult>();
        await foreach (var r in read.BookingParticipants(bookingId))
        {
            rows.Add(r);
        }

        await Assert.That(rows.Count).IsEqualTo(1); // exactly one parent row
        var row = rows[0];
        await Assert.That(row.Slot).IsEqualTo(1); // correct parent booking
        await Assert.That(row.Participants.Count).IsEqualTo(2); // to-many via backlink
        // Assert identity, not just count, so a wrong backlink/join returning 2 unrelated rows fails.
        await Assert
            .That(row.Participants.Select(p => p.Name).OrderBy(n => n))
            .IsEquivalentTo(["Ada", "Linus"]);
    }
}
