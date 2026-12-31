using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Translation;

/// <summary>A member of an entity that goes by another name.</summary>
internal sealed record MemberRename(int Entity, string From, string To);

/// <summary>A state of the same migration as the one that is read, before it or after it.</summary>
/// <param name="State">The state.</param>
/// <param name="Renames">
/// What gives its members the names that they have in the one that is read, all at once: two may exchange theirs.
/// They are followed anew each time that they are enumerated.
/// </param>
internal sealed record NearbyState(SchemaState State, IEnumerable<MemberRename> Renames)
{
    /// <summary>The states that these steps leave, for the state that the first of them finds.</summary>
    public static IEnumerable<NearbyState> LeftBy(IEnumerable<ReplayStep> steps) =>
        steps.Select(
            (x, i) =>
                new NearbyState(
                    x.After,
                    RenamedBy(steps.Take(i + 1))
                        .Select(y => new MemberRename(y.Member.Entity, y.Member.Member, y.Was))
                )
        );

    /// <summary>The states that these units find, the latest first, for the state that the last of them leaves.</summary>
    public static IEnumerable<NearbyState> FoundBy(IReadOnlyList<ReplayUnit> units) =>
        Enumerable
            .Range(0, units.Count)
            .Reverse()
            .Select(at => new NearbyState(
                units[at].Before,
                RenamedBy(units.Skip(at).SelectMany(x => x.Steps))
                    .Select(x => new MemberRename(x.Member.Entity, x.Was, x.Member.Member))
            ));

    // To follow a step reads every entity of its states, so only those that give or take a name are, and none of a
    // migration that renames nothing. Nothing is followed before the renames of a state are asked for.
    private static IEnumerable<(MemberKey Member, string Was)> RenamedBy(
        IEnumerable<ReplayStep> steps
    )
    {
        var naming = steps
            .Where(x =>
                x.Statement is Declare
                || x is MemberStep { Change: RenameMember or AddMember or DropMember }
            )
            .ToList();

        if (!naming.Any(x => x.Statement is Declare || x is MemberStep { Change: RenameMember }))
        {
            yield break;
        }

        foreach (var renamed in MemberOrigins.Of(naming).Renamed)
        {
            yield return renamed;
        }
    }
}
