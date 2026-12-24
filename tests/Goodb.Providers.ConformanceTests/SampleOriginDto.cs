namespace Goodb.Providers.ConformanceTests;

/// <summary>A user-owned record filled through an optional reference, whose members are therefore nullable.</summary>
public sealed record SampleOriginDto(int Whole, int? Level, string? Company);
