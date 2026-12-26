using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>
/// The tables of a replayed state. A state in the middle of a migration may lack what a later statement brings: the
/// target of a reference, or a member that a constraint names. The target is then looked for in the states after it, and
/// a constraint waits for its members.
/// </summary>
internal static class PhysicalLowering
{
    /// <param name="state">The state whose tables are wanted.</param>
    /// <param name="later">The states after it in its migration, in order.</param>
    /// <param name="convention">The naming convention of the migrations.</param>
    public static IReadOnlyList<PhysicalTable> TablesOf(
        SchemaState state,
        IEnumerable<SchemaState> later,
        NamingConvention convention
    )
    {
        var now = EntitiesOf(state, convention).ToList();
        var targets = new Targets(now, state.Targets, later, convention);
        var kept = state.Columns.ToLookup(x => (x.Module, x.Entity));

        return
        [
            .. now.Select(x => TableOf(x, targets, kept[(x.Module, x.Model.Name)], convention)),
        ];
    }

    private static IEnumerable<StateEntity> EntitiesOf(
        SchemaState state,
        NamingConvention convention
    )
    {
        var ids = state.Identities.ToDictionary(x => (x.Module, x.Entity), x => x.Id);

        foreach (var module in state.Modules)
        {
            var schema = EntityTables.SchemaOf(module, convention);

            foreach (var entity in module.Entities.Where(x => !x.IsTemplate))
            {
                yield return new StateEntity(
                    ids[(module.ModuleName, entity.Name)],
                    module.ModuleName,
                    schema,
                    entity,
                    KeptReferences: null
                );
            }
        }

        foreach (var kept in state.Entities)
        {
            var written =
                state.Modules.FirstOrDefault(x => x.ModuleName == kept.Module)?.ModuleSchema
                ?? state.KeptModules.FirstOrDefault(x => x.Name == kept.Module)?.Schema;

            yield return new StateEntity(
                kept.Id,
                kept.Module,
                EntityTables.SchemaOf(kept.Module, written, convention),
                kept.Entity,
                kept.References
            );
        }
    }

    private static PhysicalTable TableOf(
        StateEntity entity,
        Targets targets,
        IEnumerable<KeptColumn> keptColumns,
        NamingConvention convention
    )
    {
        var model = Complete(entity.Model);
        var references = ReferencesOf(entity, model, targets);
        var declaredHere = DeclaredWith(model, references, convention);

        var lowered = TableLowering.BuildCreateTable(
            WithoutUntypedChecks(model, declaredHere, convention),
            entity.Schema,
            convention,
            ReferenceTargets.Of(declaredHere)
        );

        var (columns, foreignKeys, awaited) = Resolved(model, lowered, references, convention);

        var declared = lowered with
        {
            Columns = columns,
            ForeignKeys = null,
            Entity = $"{entity.Module}.{model.Name}",
        };

        var kept = keptColumns.ToList();

        return new PhysicalTable(
            entity.Id,
            entity.Module,
            declared,
            [
                .. columns.Select(x => new PhysicalColumn(x.Member!, x)),
                .. kept.Select(x => new PhysicalColumn(x.Member, Column(x, convention))),
            ],
            [.. FoldedConstraints.DeclaredBy(declared), .. UniquesOf(kept)],
            entity.IsKept
                ? new HashSet<string>()
                : references.Select(x => x.Member.Name).ToHashSet(),
            foreignKeys
        )
        {
            AwaitedForeignKeys = entity.IsKept ? [] : awaited,
        };
    }

    private static List<StateReference> ReferencesOf(
        StateEntity entity,
        EntityModel model,
        Targets targets
    ) =>
        [
            .. EntityColumns
                .ToOne(model)
                .Select(x => new StateReference(
                    x,
                    entity.KeptReferences?.FirstOrDefault(y => y.Member == x.Name),
                    entity.IsKept
                        ? null
                        : targets.Of(QualifiedEntityName.From(entity.Module, model.Name), x)
                )),
        ];

    // The model with what its references are lowered against: one stand-in for each name, enough to type the column,
    // which is then set from what it really is.
    private static List<EntityModel> DeclaredWith(
        EntityModel model,
        IReadOnlyList<StateReference> references,
        NamingConvention convention
    )
    {
        // In the middle of a migration an entity may refer to itself before it has a key, as when the key itself
        // becomes that reference and a later statement drops the entity.
        var hasKey = EntityColumns.SingleKey(model) is not null;

        var standIns = references
            .Where(x => !hasKey || x.Member.TargetEntity != model.Name)
            .GroupBy(x => x.Member.TargetEntity)
            .Select(x =>
                StandIn(
                    x.Key,
                    x.First().Target?.Entity.Model,
                    x.First().Frozen?.Type ?? "Uuid",
                    convention
                )
            );

        return hasKey ? standIns.Prepend(model).ToList() : standIns.ToList();
    }

    // The columns of the references typed by the keys they are really of, and the foreign keys to the targets that are
    // there.
    private static (List<ColumnDef>, List<PhysicalForeignKey>, List<PhysicalForeignKey>) Resolved(
        EntityModel model,
        CreateTableStatement lowered,
        IReadOnlyList<StateReference> references,
        NamingConvention convention
    )
    {
        var members = lowered.Columns.Select(x => x.Member!).ToList();
        var columns = lowered.Columns.ToList();
        var foreignKeys = new List<PhysicalForeignKey>();
        var awaited = new List<PhysicalForeignKey>();

        foreach (var (member, frozen, target) in references)
        {
            var at = members.IndexOf(member.Name);

            var key = target is { Entity: var referred }
                ? EntityColumns.SingleKey(referred.Model)
                : null;

            if (key is not null && target is { Entity: var there, IsThere: var isThere })
            {
                (isThere ? foreignKeys : awaited).Add(
                    ForeignKeyOf(model, member.Name, columns[at].Name, there, key, convention)
                );
            }

            if ((key?.DslType ?? frozen?.Type) is { } type)
            {
                columns[at] = columns[at] with { DslType = GoodbType.From(type) };
            }
        }

        return (columns, foreignKeys, awaited);
    }

    private static PhysicalForeignKey ForeignKeyOf(
        EntityModel model,
        string member,
        string column,
        StateEntity target,
        PropertyModel key,
        NamingConvention convention
    )
    {
        var table = EntityTables.NameOf(model, convention);

        var definition = new ForeignKeyDef(
            ConstraintNames.Of($"{table}_{column}", "fkey"),
            column,
            TableRefOf(target, convention),
            EntityColumns.ValueColumn(key, convention)
        );

        return new PhysicalForeignKey(member, definition, target.Id, key.Name);
    }

    private static IEnumerable<ConstraintDef> UniquesOf(IEnumerable<KeptColumn> kept) =>
        kept.SelectMany(x =>
            x.Uniques.Select(name => new ConstraintDef(
                ConstraintIrKind.Unique,
                [x.Column],
                null,
                name
            ))
        );

    // Without the constraints that name a member which the entity does not have yet.
    private static EntityModel Complete(EntityModel model) =>
        model.WithoutConstraints(
            (constraint, _) =>
                constraint.Targets.Any(x => !model.Has(x))
                || constraint
                    .Check?.DescendantsAndSelf()
                    .OfType<NameExpression>()
                    .Any(x => !model.Has(x.Segments[0].Text)) == true
        );

    // Without the checks that do not type in the middle of a migration, as one over a member whose type a later
    // statement of the file takes it away with.
    private static EntityModel WithoutUntypedChecks(
        EntityModel model,
        IReadOnlyList<EntityModel> declared,
        NamingConvention convention
    )
    {
        var members = EntityColumns.ConstraintMembers(
            model,
            EntityColumns.KeyTypes(declared),
            convention
        );

        return model.WithoutConstraints(
            (constraint, _) =>
                constraint.Check is not null
                && CheckDefinition.Condition(constraint, model.Name, members, convention, [])
                    is null
        );
    }

    private static EntityModel StandIn(
        string name,
        EntityModel? target,
        string keyType,
        NamingConvention convention
    ) =>
        target is not null && EntityColumns.SingleKey(target) is not null
            ? DeclarationRules.KeyOnly(target)
            : DeclarationRules.WithAPlainKey(
                new EntityModel(
                    name,
                    new EquatableArray<PropertyModel>([]),
                    new EquatableArray<ReferenceModel>([])
                )
            ) with
            {
                Properties = new EquatableArray<PropertyModel>([
                    new PropertyModel("id", keyType, keyType, false, true, false),
                ]),
            };

    private static TableRef TableRefOf(StateEntity entity, NamingConvention convention) =>
        EntityTables.Of(entity.Model, entity.Schema, convention);

    // A kept column is nullable and keeps the default that new rows had.
    private static ColumnDef Column(KeptColumn kept, NamingConvention convention)
    {
        var member = new PropertyModel(
            kept.Member,
            kept.Type,
            kept.Type,
            IsNullable: true,
            IsPrimary: false,
            kept.IsConcurrency
        )
        {
            Default = kept.Default,
        };

        return new ColumnDef(
            kept.Column,
            GoodbType.From(kept.Type),
            NotNull: false,
            PrimaryKey: false,
            ColumnDefaults.Of(member),
            kept.Member
        );
    }

    private sealed record StateReference(
        ReferenceModel Member,
        KeptColumn? Frozen,
        (StateEntity Entity, bool IsThere)? Target
    );

    private sealed record StateEntity(
        int Id,
        string Module,
        string Schema,
        EntityModel Model,
        IReadOnlyList<KeptColumn>? KeptReferences
    )
    {
        public bool IsKept => KeptReferences is not null;
    }

    // What a reference means: the entity that the state says, or else the one of its name in its module, as it is now
    // or as it comes later.
    private sealed class Targets(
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

            var awaited = QualifiedEntityName.From(owner.Module, reference.TargetEntity);

            if (Among(now, awaited) is { } declared)
            {
                return (declared, true);
            }

            foreach (var state in later)
            {
                if (Among([.. EntitiesOf(state, convention)], awaited) is { } coming)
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
}
