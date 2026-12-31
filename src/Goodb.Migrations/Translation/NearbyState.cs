using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Translation;

/// <summary>A state of the same migration as the one that is read, before it or after it.</summary>
/// <param name="State">The state.</param>
/// <param name="Between">The steps from the earlier of the two to the later, in their order.</param>
internal sealed record NearbyState(SchemaState State, IEnumerable<ReplayStep> Between)
{
    /// <summary>The states that these steps leave, for the state that the first of them finds.</summary>
    public static IEnumerable<NearbyState> LeftBy(IEnumerable<ReplayStep> steps) =>
        steps.Select((x, i) => new NearbyState(x.After, steps.Take(i + 1)));

    /// <summary>The states that these units find, the latest first, for the state that the last of them leaves.</summary>
    public static IEnumerable<NearbyState> FoundBy(IReadOnlyList<ReplayUnit> units) =>
        Enumerable
            .Range(0, units.Count)
            .Reverse()
            .Select(at => new NearbyState(
                units[at].Before,
                units.Skip(at).SelectMany(x => x.Steps)
            ));
}
