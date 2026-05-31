using Dormant.FunctionalTests.Domain;
using Dormant.FunctionalTests.Domain.Scheduling;
using Dormant.FunctionalTests.Infra;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.FunctionalTests.UseCases.Scheduling;

/// <summary>
/// Feature 009 projection into a user-owned record (<c>BookingDigest</c>, the Clean-Arch boundary),
/// and a mutation-level <c>with</c> value flow (<c>book_with_participant</c>): a bound Booking insert
/// feeds the dependent Participant insert; the returned participant id links back to the bound booking.
/// </summary>
public sealed class ProjectionUseCases
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task Booking_digest_into_record()
    {
        await using var session = await PostgresFixture.OpenSessionAsync();
        var resourceId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        var name = "dig-" + Guid.NewGuid();
        await session.CreateResource(resourceId, name, T0, T0);
        await session.CreateBooking(bookingId, resourceId, 401, 3, T0, T0.AddHours(1), T0, T0);
        await session.CommitAsync();

        BookingDigest? digest = null;
        await foreach (var row in session.BookingDigest(bookingId))
        {
            digest = row;
        }

        await Assert.That(digest).IsNotNull();
        await Assert.That(digest!.ResourceName).IsEqualTo(name);
        await Assert.That(digest.Slot).IsEqualTo(3);
    }

    [Test]
    public async Task Book_with_participant_flows_id()
    {
        var resourceId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        await using (var setup = await PostgresFixture.OpenSessionAsync())
        {
            await setup.CreateResource(resourceId, "flow-" + Guid.NewGuid(), T0, T0);
            await setup.CommitAsync();
        }

        await using var session = await PostgresFixture.OpenSessionAsync();
        // Mutation-level `with`: the bound Booking insert's id flows into the Participant insert.
        var participantId = await session.BookWithParticipant(
            bookingId,
            resourceId,
            402,
            1,
            T0,
            T0.AddHours(1),
            T0,
            T0,
            Guid.NewGuid(),
            "Grace"
        );
        await session.CommitAsync();

        var participant = await session.GetAsync<Participant>(participantId);
        await Assert.That(participant).IsNotNull();
        await Assert.That(participant!.BookingId).IsEqualTo(bookingId);
        await Assert.That(participant.Name).IsEqualTo("Grace");
    }
}
