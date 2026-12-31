using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Matching;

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

    public QualifiedEntityName QualifiedName => Target.QualifiedName;

    public bool IsRestored => Kept is not null;

    /// <summary>
    /// The constraints that a kept entity comes back with and that name a part (040) which the key of a reference has no more:
    /// <see cref="Source"/> has none of them.
    /// </summary>
    public IEnumerable<(
        ConstraintModel Constraint,
        PropertyModel? Owner
    )> ConstraintsOfPartsThatLeft =>
        Kept is null
            ? []
            : Kept
                .Entity.Constrained()
                .Where(x =>
                    x.Constraint.NamedParts.Any()
                    && x.Constraint.NamedParts.Concat(x.Constraint.Targets)
                        .All(name => Source.Model.Has(PartName.MemberOf(name)))
                    && !Source.Model.Constrained().Any(y => y.Constraint == x.Constraint)
                );

    /// <summary>The indexes that it comes back with and that name such a part (096).</summary>
    public IEnumerable<IndexModel> IndexesOfPartsThatLeft =>
        Kept is null
            ? []
            : Kept.Entity.Indexes.Where(x =>
                x.NamesAPart
                && x.NamedMembers.All(Source.Model.Has)
                && !Source.Model.Indexes.Contains(x)
            );

    /// <summary>
    /// Whether the entity is external on either side (049): one statement declares it whole and touches no column, so
    /// that the rules of a change to its members ask nothing of it.
    /// </summary>
    public bool IsDeclaredWhole => Source.Model.IsExternal || Target.Model.IsExternal;

    /// <summary>Whether what refers to the entity cannot stay as it is: other members, or a key that no
    /// <c>alter</c> gives.</summary>
    public bool HasAnotherKey =>
        !Source.HasKeyOf(Target)
        || Source.Key.Any(x =>
            Target.Member(x) is { } member && !ColumnAlteration.Allows(Source.Member(x)!, member)
        );

    public EntityDifference Difference => new(Source, Target);

    /// <summary>The members of the project that are neither live nor kept.</summary>
    public IEnumerable<MemberShape> AddedMembers =>
        Difference.NewMembers.Where(x => KeptColumn(x.Name) is null);

    /// <summary>The members of the project that come back from being kept.</summary>
    public IEnumerable<MemberShape> RestoredMembers =>
        Difference.NewMembers.Where(x => KeptColumn(x.Name) is not null);

    /// <summary>The kept column of a member of the project that has the name of a kept one.</summary>
    public KeptColumn? KeptColumn(string member) =>
        KeptColumns.FirstOrDefault(x => x.Member == member);
}
