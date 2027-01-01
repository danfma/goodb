using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// An entity that the migrations have, while the new keys of external entities wait: without what is new in it and reads
/// one of those.
/// </summary>
internal sealed class EntityBeforeKeys
{
    private readonly EntityShape _entity;
    private readonly EntityModel _known;
    private readonly HashSet<string> _staying;

    /// <param name="entity">The entity of the project.</param>
    /// <param name="known">The entity as the migrations have it, live or kept.</param>
    /// <param name="waiting">What a new reference waits for: those external entities, and the new ones that reach them.</param>
    public EntityBeforeKeys(
        EntityShape entity,
        EntityModel known,
        IReadOnlySet<QualifiedEntityName> waiting
    )
    {
        _entity = entity;
        _known = known;

        var reaching = entity
            .Members.Where(x => x.IsReference && waiting.Contains(entity.TargetOf(x)))
            .ToList();

        _staying = reaching.Where(x => known.Has(x.Name)).Select(x => x.Name).ToHashSet();

        // One that the key or a policy of its entity reads is added over the key that there is.
        Postponed =
        [
            .. reaching.Where(x =>
                !known.Has(x.Name)
                && !entity.Key.Contains(x.Name)
                && !PolicyLines.Between(entity.Model, WithoutPolicies(entity.Model)).Holds(x.Name)
            ),
        ];
    }

    /// <summary>The new references that wait.</summary>
    public IReadOnlyList<MemberShape> Postponed { get; }

    public QualifiedEntityName Name => _entity.QualifiedName;

    /// <summary>Whether a reference that the entity has goes to one of those now, and to another entity before.</summary>
    public bool HasAnotherTargetIn(IReadOnlySet<QualifiedEntityName> waiting) =>
        _entity.Members.Any(x =>
            waiting.Contains(_entity.TargetOf(x))
            && _known.References.FirstOrDefault(y => y.Name == x.Name) is { } given
            && QualifiedEntityName.Meant(_entity.Module, given.TargetWrittenIn(_entity.Module))
                != _entity.TargetOf(x)
        );

    /// <summary>What the migration goes to, of the entity as the project declares it.</summary>
    public EntityModel TargetOf(EntityModel declared)
    {
        // A rule over a part of the new key comes with it.
        return Without(declared, Postponed.Select(x => x.Name))
            .WithoutConstraints((x, _) => IsNewOverAKey(x.NamedParts))
            .WithoutIndexes(x => IsNewOverAKey(x.NamedParts));
    }

    private bool IsNewOverAKey(IEnumerable<string> parts) =>
        parts.Any(x => _staying.Contains(PartName.MemberOf(x)) && !IsNamedAlready(x));

    private bool IsNamedAlready(string part) =>
        _known.Constrained().Any(x => x.Constraint.NamedParts.Contains(part))
        || _known.Indexes.Any(x => x.NamedParts.Contains(part));

    /// <summary>The entity without those members, nor what names them.</summary>
    public static EntityModel Without(EntityModel entity, IEnumerable<string> members) =>
        members.Aggregate(
            entity,
            (model, member) =>
                model
                    .WithoutMember(member)
                    .WithoutConstraints((x, _) => MemberDeclarations.Names(x, member))
                    .WithoutIndexes(x => x.NamedMembers.Contains(member))
        );

    private static EntityModel WithoutPolicies(EntityModel model) =>
        model with
        {
            Policies = new EquatableArray<PolicyModel>([]),
        };
}
