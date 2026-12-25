namespace Goodb.Providers.ConformanceTests;

/// <summary>A user-owned record that takes collections of values (037).</summary>
public sealed record CrateLabelsDto(
    IReadOnlySet<string> Tags,
    IReadOnlyDictionary<string, string> Titles
);
