using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>
/// What the references of a state mean: the entity that the state says, or else the one of its name in its module, as it
/// is now or as it comes later.
/// </summary>
internal sealed class StateTargets(
    IReadOnlyList<StateEntity> now,
    IReadOnlyList<ReferenceTarget> bound,
    IEnumerable<SchemaState> later,
    NamingConvention convention
)
{
    private readonly Dictionary<
        (QualifiedEntityName Owner, string Member),
        QualifiedEntityName
    > _bound = bound.ToDictionary(x => (x.Owner, x.Member), x => x.Target);

    public (StateEntity Entity, bool IsThere)? Of(
        QualifiedEntityName owner,
        ReferenceModel reference
    )
    {
        if (_bound.TryGetValue((owner, reference.Name), out var target))
        {
            return Among(now, target) is { } here ? (here, true) : null;
        }

        var awaited = QualifiedEntityName.From(
            reference.TargetModule ?? owner.Module,
            reference.TargetEntity
        );

        if (Among(now, awaited) is { } declared)
        {
            return (declared, true);
        }

        foreach (var state in later)
        {
            if (Among([.. StateEntity.AllOf(state, convention)], awaited) is { } coming)
            {
                return (coming, false);
            }
        }

        return null;
    }

    private static StateEntity? Among(
        IReadOnlyList<StateEntity> entities,
        QualifiedEntityName name
    ) => entities.FirstOrDefault(x => x.Module == name.Module && x.Model.Name == name.Entity);
}
