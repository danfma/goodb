using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>
/// The references of a state near the one that is translated, under the names that the members have in the latter. The
/// state is read once, and not before something is asked of it.
/// </summary>
internal sealed class NearbyReferences
{
    private readonly NamingConvention _convention;
    private readonly Lazy<(List<StateEntity> Entities, StateTargets Targets)> _state;
    private readonly Dictionary<int, EntityReferences?> _byEntity = [];

    public NearbyReferences(NearbyState nearby, NamingConvention convention)
    {
        _convention = convention;
        _state = new(() => Read(nearby, convention));
    }

    /// <summary>The columns of the reference there, when it is the same and fits its target; else null.</summary>
    public IReadOnlyList<ReferenceColumn>? FittingColumns(int entityId, StateReference written)
    {
        if (Of(entityId) is not { } there)
        {
            return null;
        }

        // Against the stand-in for a target that the state does not have, nothing says what its columns are.
        var member = there
            .References.FirstOrDefault(x => x.Target is not null && x.IsTheSameAs(written))
            ?.Member;

        return member is not null && there.Fits(member, _convention)
            ? there.ColumnsOf(member, _convention)
            : null;
    }

    private EntityReferences? Of(int entityId)
    {
        if (_byEntity.TryGetValue(entityId, out var read))
        {
            return read;
        }

        var (entities, targets) = _state.Value;

        var references = entities.FirstOrDefault(x => x.Id == entityId && !x.IsKept) is { } entity
            ? EntityReferences.Of(entity, targets, _convention)
            : null;

        _byEntity.Add(entityId, references);

        return references;
    }

    private static (List<StateEntity> Entities, StateTargets Targets) Read(
        NearbyState nearby,
        NamingConvention convention
    )
    {
        var (entities, bound) = UnderOtherNames(
            [.. StateEntity.AllOf(nearby.State, convention)],
            nearby.State.Targets,
            nearby.Renames,
            convention
        );

        return (entities, new StateTargets(entities, bound, [], convention));
    }

    // The entities of a state as if their members had always had the names of another one, and what their references
    // mean by those names. A kept entity stays as it was kept.
    private static (
        List<StateEntity> Entities,
        IReadOnlyList<ReferenceTarget> Bound
    ) UnderOtherNames(
        List<StateEntity> entities,
        IReadOnlyList<ReferenceTarget> bound,
        IEnumerable<MemberRename> renames,
        NamingConvention convention
    )
    {
        var byEntity = renames.ToLookup(x => x.Entity);

        var inOrder = entities
            .Where(x => !x.IsKept && byEntity.Contains(x.Id))
            .ToDictionary(x => x.Id, x => InOrder(x.Model, [.. byEntity[x.Id]]));

        if (inOrder.Count == 0)
        {
            return (entities, bound);
        }

        var targets = new StateTargets(entities, bound, [], convention);

        var renamed = entities.Select(x =>
            x.IsKept ? x : x with { Model = OwnRenamed(x, PartsRenamed(x)) }
        );

        var ids = entities.Where(x => !x.IsKept).ToDictionary(x => x.Name, x => x.Id);

        var bindings = bound.Select(x =>
            ids.TryGetValue(x.Owner, out var id)
                ? x with
                {
                    Member = RenamesOf(id)
                        .Aggregate(x.Member, (name, y) => name == y.From ? y.To : name),
                }
                : x
        );

        return ([.. renamed], [.. bindings]);

        IReadOnlyList<MemberRename> RenamesOf(int entity) => inOrder.GetValueOrDefault(entity, []);

        EntityModel OwnRenamed(StateEntity entity, EntityModel model) =>
            RenamesOf(entity.Id).Aggregate(model, (x, y) => x.Renamed(y.From, y.To));

        // Before the members of the entity itself, while its references have the names that they are found by.
        EntityModel PartsRenamed(StateEntity entity) =>
            entity.Model.References.Aggregate(
                entity.Model,
                (model, reference) =>
                    targets.Of(entity.Name, reference) is { Entity.Id: var target }
                        ? RenamesOf(target)
                            .Aggregate(
                                model,
                                (x, y) => x.WithPartRenamed(reference.Name, y.From, y.To)
                            )
                        : model
            );
    }

    // The renames one after the other, as members may exchange their names: each goes by a name that no member can have.
    // So does one that is in the way, which the other state does not have.
    private static IReadOnlyList<MemberRename> InOrder(
        EntityModel model,
        IReadOnlyList<MemberRename> renames
    )
    {
        var leaving = renames.Select(x => x.From).ToHashSet();

        return
        [
            .. renames
                .Where(x => !leaving.Contains(x.To) && model.Has(x.To))
                .Select(x => x with { From = x.To, To = $"$${x.To}" }),
            .. renames.Select(x => x with { To = $"${x.From}" }),
            .. renames.Select(x => x with { From = $"${x.From}" }),
        ];
    }
}
