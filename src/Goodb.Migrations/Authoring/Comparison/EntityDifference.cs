using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>An entity of both sides.</summary>
/// <param name="Before">As the migrations give it.</param>
/// <param name="After">As the project declares it.</param>
internal sealed record EntityDifference(EntityShape Before, EntityShape After)
{
    public bool IsTableChanged => !Before.HasTableOf(After);

    public IReadOnlyList<MemberShape> NewMembers =>
        [.. After.Members.Where(x => Before.Member(x.Name) is null)];

    public IReadOnlyList<MemberShape> GoneMembers =>
        [.. Before.Members.Where(x => After.Member(x.Name) is null)];

    /// <summary>Members of both whose column, or a constraint over it alone, is not the same.</summary>
    public IReadOnlyList<string> ChangedMembers =>
        [
            .. After
                .Members.Where(x =>
                    Before.Member(x.Name) is { } old
                    && (
                        old != x
                        || !HaveTheSame(
                            Before.ConstraintsOf(x.Name).ToList(),
                            After.ConstraintsOf(x.Name).ToList()
                        )
                    )
                )
                .Select(x => x.Name),
        ];

    /// <summary>Constraints of the entity that the project has and the migrations do not, under that name.</summary>
    public IReadOnlyList<ComparedConstraint> NewConstraints =>
        Missing(After.ConstraintsOfTheEntity, Before.ConstraintsOfTheEntity.ToList());

    /// <summary>Constraints of the entity that the migrations give and the project does not have under that name.</summary>
    public IReadOnlyList<ComparedConstraint> GoneConstraints =>
        Missing(Before.ConstraintsOfTheEntity, After.ConstraintsOfTheEntity.ToList());

    /// <summary>Indexes that the project has and the migrations do not, under that name.</summary>
    public IReadOnlyList<ComparedIndex> NewIndexes =>
        [.. After.Indexes.Where(x => !Before.Indexes.Any(y => StaysAs(y, x)))];

    /// <summary>Indexes that the migrations give and the project does not have under that name.</summary>
    public IReadOnlyList<ComparedIndex> GoneIndexes =>
        [.. Before.Indexes.Where(x => !After.Indexes.Any(y => StaysAs(x, y)))];

    public bool IsEmpty =>
        !IsTableChanged
        && NewMembers.Count == 0
        && GoneMembers.Count == 0
        && ChangedMembers.Count == 0
        && NewConstraints.Count == 0
        && GoneConstraints.Count == 0
        && NewIndexes.Count == 0
        && GoneIndexes.Count == 0;

    // The members change under the declaration that the migrations have, which then has to say the same as the other.
    // One that names a member that goes, goes with it, and leaves the index to the others.
    private bool StaysAs(ComparedIndex before, ComparedIndex after)
    {
        if (!before.IsSameAs(after))
        {
            return false;
        }

        var staying = before.Declarations.Where(x => x.NamedMembers.All(After.Model.Has)).ToList();

        return staying.Count > 0
            && staying.All(x =>
                After.HasParts(x.NamedParts)
                && After.HasOneMeaningFor(x.WrittenNames, after.Declaration.WrittenNames)
            );
    }

    private static bool HaveTheSame(
        IReadOnlyList<ComparedConstraint> before,
        IReadOnlyList<ComparedConstraint> after
    ) => Missing(before, after).Count == 0 && Missing(after, before).Count == 0;

    // Compared as sets: the order they are written in changes nothing.
    private static List<ComparedConstraint> Missing(
        IEnumerable<ComparedConstraint> of,
        IReadOnlyList<ComparedConstraint> among
    ) => [.. of.Where(x => !among.Any(x.IsSameAs))];
}
