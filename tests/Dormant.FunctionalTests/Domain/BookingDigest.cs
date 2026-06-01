namespace Dormant.FunctionalTests.Domain;

/// <summary>
/// A user-owned plain record (the Clean-Arch boundary) targeted by the <c>booking_digest</c> query's
/// <c>into</c> (Feature 009 US3). Carries no Dormant types; matched structurally by declaration order.
/// </summary>
public sealed record BookingDigest(string ResourceName, int Slot);
