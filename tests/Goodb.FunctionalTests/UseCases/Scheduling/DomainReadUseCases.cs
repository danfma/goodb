using Goodb.FunctionalTests.Domain.Scheduling;
using Goodb.FunctionalTests.Infra;
using Goodb.FunctionalTests.Reservations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.FunctionalTests.UseCases.Scheduling;

/// <summary>046: one query fills an object of a domain that has no reference to Goodb, with its children.</summary>
public sealed class DomainReadUseCases
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task A_reservation_is_read_into_the_types_of_the_domain()
    {
        var roomId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        var attendeeId = Guid.NewGuid();
        var name = "room-" + Guid.NewGuid();
        var day = PostgresFixture.NextDay();

        await using (var write = await PostgresFixture.OpenSessionAsync())
        {
            await write.CreateResource(roomId, name, T0, T0);
            await write.CreateBooking(bookingId, roomId, day, 2, T0, T0.AddHours(1), T0, T0);
            await write.AddParticipant(attendeeId, bookingId, "Ada");
            await write.AddParticipant(Guid.NewGuid(), bookingId, "Grace");
        }

        await using var read = await PostgresFixture.OpenSessionAsync();
        var rows = new List<Reservation>();

        await foreach (var row in read.Reservation(bookingId))
        {
            rows.Add(row);
        }

        var reservation = rows.Single();

        await Assert.That(reservation.Resource).IsEqualTo(new Room(roomId, name));
        await Assert.That(reservation.Day).IsEqualTo(day);
        await Assert.That(reservation.Participants.Count).IsEqualTo(2);
        await Assert.That(reservation.IsAttendedBy(attendeeId)).IsTrue();
        await Assert.That(reservation.IsAttendedBy(Guid.NewGuid())).IsFalse();
    }
}
