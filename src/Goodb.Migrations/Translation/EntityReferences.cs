using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>A reference of an entity of a replayed state.</summary>
/// <param name="Member">The reference as it is written.</param>
/// <param name="Frozen">What it was when it was kept, for one of a kept entity; else null.</param>
/// <param name="Target">The entity that it means and whether the state has it, or null when nothing says.</param>
internal sealed record StateReference(
    ReferenceModel Member,
    KeptColumn? Frozen,
    (StateEntity Entity, bool IsThere)? Target
)
{
    /// <summary>Whether it is that one in another state. The target is told by what it is, whatever it is called.</summary>
    public bool IsTheSameAs(StateReference other) =>
        Member.Name == other.Member.Name
        && Target?.Entity.Id == other.Target?.Entity.Id
        && Member
            .KeyParts.Select(x => x.Written)
            .SequenceEqual(other.Member.KeyParts.Select(x => x.Written));
}

/// <summary>The references of one entity of a replayed state, and the columns that they have there.</summary>
/// <param name="Entity">The entity.</param>
/// <param name="Model">It without what names a member that it does not have yet.</param>
/// <param name="References">Its references.</param>
/// <param name="Declared">The model with what its references are lowered against.</param>
/// <param name="Targets">The columns of the references by those, or as they were kept.</param>
internal sealed record EntityReferences(
    StateEntity Entity,
    EntityModel Model,
    IReadOnlyList<StateReference> References,
    IReadOnlyList<EntityModel> Declared,
    ReferenceTargets Targets
)
{
    public static EntityReferences Of(
        StateEntity entity,
        StateTargets targets,
        NamingConvention convention
    )
    {
        var model = Complete(entity.Model);
        var references = ReferencesOf(entity, model, targets);
        var declared = DeclaredWith(model, references, targets, convention);

        var referred = entity.KeptReferences is { } left
            ? KeptColumns.TargetsOf(declared, left, entity.KeptShared)
            : ReferenceTargets.Of(declared);

        return new EntityReferences(entity, model, references, declared, referred);
    }

    public IReadOnlyList<ReferenceColumn> ColumnsOf(
        ReferenceModel member,
        NamingConvention convention
    ) => Targets.ColumnsOf(Model, member, convention);

    /// <summary>Whether the target has what the reference shares, so that its columns are those that it says.</summary>
    public bool Fits(ReferenceModel member, NamingConvention convention) =>
        Targets.SharedProblemOf(Model, member, convention) is not { HoldsColumns: false };

    private static List<StateReference> ReferencesOf(
        StateEntity entity,
        EntityModel model,
        StateTargets targets
    ) =>
        [
            .. EntityColumns
                .ToOne(model)
                .Select(x => new StateReference(
                    x,
                    entity.KeptReferences?.FirstOrDefault(y => y.Member == x.Name),
                    entity.IsKept ? null : targets.Of(entity.Name, x)
                )),
        ];

    // The model with what its references are lowered against: one stand-in for each name, enough to type the columns,
    // which are then set from what they really are. A composite key may hold references, whose targets are followed.
    private static List<EntityModel> DeclaredWith(
        EntityModel model,
        IReadOnlyList<StateReference> references,
        StateTargets targets,
        NamingConvention convention
    )
    {
        // In the middle of a migration an entity may refer to itself before it has a key, as when the key itself
        // becomes that reference and a later statement drops the entity.
        var hasKey = EntityColumns.HasIdentity(model) || UniqueKeys.UniquesOf(model).Any();
        var declared = new List<EntityModel>();
        var named = new HashSet<(string?, string)>();

        if (hasKey)
        {
            declared.Add(model);
            named.Add((model.Module, model.Name));
        }

        // What names a member of a target is read with it, whichever of them is stood in for first.
        var referring = ReachedFrom(model, references, targets);

        var pending = new Queue<(ReferenceModel Member, StateEntity? Target, KeptColumn? Frozen)>(
            references.Select(x => (x.Member, x.Target?.Entity, x.Frozen))
        );

        while (pending.Count > 0)
        {
            var (member, target, frozen) = pending.Dequeue();

            if (!named.Add((member.TargetModule, member.TargetEntity)))
            {
                continue;
            }

            var standIn = StandIn(member, target?.Model, frozen, referring);
            declared.Add(standIn);

            foreach (var part in EntityColumns.ToOne(standIn))
            {
                var there = target is null ? null : targets.Of(target.Name, part);
                pending.Enqueue((part, there?.Entity, null));
            }
        }

        return declared;
    }

    // The model and each entity that its references lead to, through any number of them.
    private static List<EntityModel> ReachedFrom(
        EntityModel model,
        IReadOnlyList<StateReference> references,
        StateTargets targets
    )
    {
        var reached = new List<EntityModel> { model };
        var seen = new HashSet<int>();

        var pending = new Queue<StateEntity>(
            references.Select(x => x.Target?.Entity).OfType<StateEntity>()
        );

        while (pending.Count > 0)
        {
            var next = pending.Dequeue();

            if (!seen.Add(next.Id))
            {
                continue;
            }

            reached.Add(next.Model);

            foreach (var part in EntityColumns.ToOne(next.Model))
            {
                if (targets.Of(next.Name, part) is { Entity: var there })
                {
                    pending.Enqueue(there);
                }
            }
        }

        return reached;
    }

    // Without the constraints and the indexes that name a member which the entity does not have yet.
    private static EntityModel Complete(EntityModel model) =>
        model
            .WithoutIndexes(x => x.NamedMembers.Any(m => !model.Has(m)))
            .WithoutConstraints(
                (constraint, _) =>
                    constraint.Targets.Any(x => !model.Has(PartName.MemberOf(x)))
                    || constraint
                        .Check?.DescendantsAndSelf()
                        .OfType<NameExpression>()
                        .Any(x => !model.Has(x.Segments[0].Text)) == true
            );

    private static EntityModel StandIn(
        ReferenceModel member,
        EntityModel? target,
        KeptColumn? frozen,
        IEnumerable<EntityModel> referring
    ) =>
        target is not null && (EntityColumns.HasIdentity(target) || member.HasExplicitKey)
            ? DeclarationRules.KeyOnly(target, referring)
            : KeptKeys.WithKeyOf(
                new EntityModel(
                    member.TargetEntity,
                    new EquatableArray<PropertyModel>([]),
                    new EquatableArray<ReferenceModel>([])
                )
                {
                    Module = member.TargetModule,
                },
                frozen
            );
}
