using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>An entity of the project that the migrations have too, live or kept.</summary>
/// <param name="Source">As the migrations give it; a kept one as it comes back.</param>
/// <param name="Target">As the project declares it.</param>
/// <param name="Kept">What was kept of the entity, when it is kept.</param>
/// <param name="KeptColumns">The members that were kept one by one.</param>
internal sealed record EntityPair(
    EntityShape Source,
    EntityShape Target,
    KeptEntity? Kept,
    IReadOnlyList<KeptColumn> KeptColumns
)
{
    public string Module => Target.Module;

    public string Name => Target.Name;

    public string QualifiedName => Target.QualifiedName;

    public bool IsRestored => Kept is not null;

    public EntityDifference Difference => new(Source, Target);

    /// <summary>The kept column of a member of the project that has the name of a kept one.</summary>
    public KeptColumn? KeptColumn(string member) =>
        KeptColumns.FirstOrDefault(x => x.Member == member);

    /// <summary>The members of the project that are neither live nor kept.</summary>
    public IEnumerable<MemberShape> AddedMembers =>
        Difference.NewMembers.Where(x => KeptColumn(x.Name) is null);

    /// <summary>The members of the project that come back from being kept.</summary>
    public IEnumerable<MemberShape> RestoredMembers =>
        Difference.NewMembers.Where(x => KeptColumn(x.Name) is not null);
}
