namespace Goodb.Providers.ConformanceTests;

/// <summary>A user-owned record filled with wall-clock times.</summary>
public sealed record VisitTimesDto(DateTime At, DateTime? Ends);
