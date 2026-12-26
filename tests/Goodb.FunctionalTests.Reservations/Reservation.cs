namespace Goodb.FunctionalTests.Reservations;

/// <summary>A reservation as this domain sees it: the room that is taken and who attends.</summary>
public sealed record Reservation(
    Guid Id,
    int Day,
    int Slot,
    Room Room,
    IReadOnlySet<Attendee> Attendees
)
{
    public bool IsAttendedBy(Guid attendee) =>
        Attendees.Contains(new Attendee(attendee, string.Empty));
}

public sealed record Room(Guid Id, string Name);

public sealed record Attendee(Guid Id, string Name);
