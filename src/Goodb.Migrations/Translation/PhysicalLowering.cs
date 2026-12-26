using Goodb.Migrations.Changes.PostgreSql;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;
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
        var targets = new Targets(now, later, convention);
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
                )
                {
                    Sessions = module.Sessions,
                };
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
            )
            {
                Sessions =
                    state.Modules.FirstOrDefault(x => x.ModuleName == kept.Module)?.Sessions
                    ?? state.KeptModules.FirstOrDefault(x => x.Name == kept.Module)?.Sessions
                    ?? new([]),
            };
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
        var declaredHere = DeclaredWith(model, references, entity.Module, targets, convention);

        var referred = ReferenceTargets.Of(declaredHere);

        var lowered = TableLowering.BuildCreateTable(
            WithoutUntypedChecks(model, referred, convention),
            entity.Schema,
            convention,
            referred,
            entity.Sessions
        );

        var (columns, foreignKeys) = Resolved(model, lowered, references, referred, convention);
        var held = PartsOf(entity.Module, model, references, targets, referred, convention);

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
                .. columns.Select(x =>
                    held.TryGetValue(x.Name, out var part)
                        ? new PhysicalColumn(x.Member!, x, part.Part) { Path = part.Path }
                        : new PhysicalColumn(x.Member!, x)
                ),
                .. kept.SelectMany(x => Columns(x, convention)),
            ],
            [.. DerivedNames.Kept(declared), .. UniquesOf(kept)],
            entity.IsKept
                ? new HashSet<string>()
                : references.Select(x => x.Member.Name).ToHashSet(),
            foreignKeys
        );
    }

    // The part of the key that each column of a reference to a key of several holds, by the column.
    private static Dictionary<string, (string Part, EquatableArray<MemberKey> Path)> PartsOf(
        string module,
        EntityModel model,
        IReadOnlyList<StateReference> references,
        Targets targets,
        ReferenceTargets referred,
        NamingConvention convention
    ) =>
        references
            .Where(x => IsOfSeveralColumns(x.Member, referred))
            .Select(x => (x.Target, Columns: referred.ColumnsOf(model, x.Member, convention).Own()))
            .SelectMany(x =>
                x.Columns.Select(column =>
                    (
                        column.Column,
                        column.Referenced,
                        Path: MembersAlong(module, x.Target?.Entity, column.Path, targets)
                    )
                )
            )
            .ToDictionary(x => x.Column, x => (x.Referenced, x.Path));

    // Whether the key that a reference refers to is of several columns, whatever of it the owner shares.
    private static bool IsOfSeveralColumns(ReferenceModel member, ReferenceTargets referred) =>
        referred.Target(member) is { } target && EntityColumns.HasCompositeKey(target);

    // Each member of the path in the entity that has it; none when an entity of the path is not there.
    private static EquatableArray<MemberKey> MembersAlong(
        string module,
        StateEntity? target,
        IReadOnlyList<string> path,
        Targets targets
    )
    {
        var members = new List<MemberKey>();
        var entity = target;

        foreach (var name in path)
        {
            if (entity is null)
            {
                return new EquatableArray<MemberKey>([]);
            }

            members.Add(new MemberKey(entity.Id, name));
            var next = entity.Model.References.FirstOrDefault(x => x.Name == name);
            entity = next is null ? null : targets.Of(module, next.TargetEntity)?.Entity;
        }

        return new EquatableArray<MemberKey>([.. members]);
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
                    entity.IsKept ? null : targets.Of(entity.Module, x.TargetEntity)
                )),
        ];

    // The model with what its references are lowered against: one stand-in for each name, enough to type the columns,
    // which are then set from what they really are. A composite key may hold references, whose targets are followed.
    private static List<EntityModel> DeclaredWith(
        EntityModel model,
        IReadOnlyList<StateReference> references,
        string module,
        Targets targets,
        NamingConvention convention
    )
    {
        // In the middle of a migration an entity may refer to itself before it has a key, as when the key itself
        // becomes that reference and a later statement drops the entity.
        var hasKey = EntityColumns.HasIdentity(model);
        var declared = new List<EntityModel>();
        var named = new HashSet<string>(StringComparer.Ordinal);

        if (hasKey)
        {
            declared.Add(model);
            named.Add(model.Name);
        }

        // What names a member of a target is read with it, whichever of them is stood in for first.
        var referring = ReachedFrom(model, references, module, targets);

        var pending = new Queue<(string Name, EntityModel? Target, StandInKey Key)>(
            references.Select(x =>
                (x.Member.TargetEntity, x.Target?.Entity.Model, StandInKey.Of(x.Frozen))
            )
        );

        while (pending.Count > 0)
        {
            var (name, target, key) = pending.Dequeue();

            if (!named.Add(name))
            {
                continue;
            }

            var standIn = StandIn(name, target, key, referring);
            declared.Add(standIn);

            foreach (var part in EntityColumns.ToOne(standIn))
            {
                var there = targets.Of(module, part.TargetEntity);
                pending.Enqueue((part.TargetEntity, there?.Entity.Model, StandInKey.Unknown));
            }
        }

        return declared;
    }

    // The model and each entity that its references lead to, through any number of them.
    private static List<EntityModel> ReachedFrom(
        EntityModel model,
        IReadOnlyList<StateReference> references,
        string module,
        Targets targets
    )
    {
        var reached = new List<EntityModel> { model };
        var seen = new HashSet<string>(StringComparer.Ordinal);

        var pending = new Queue<EntityModel>(
            references.Select(x => x.Target?.Entity.Model).OfType<EntityModel>()
        );

        while (pending.Count > 0)
        {
            var next = pending.Dequeue();

            if (!seen.Add(next.Name))
            {
                continue;
            }

            reached.Add(next);

            foreach (var part in EntityColumns.ToOne(next))
            {
                if (targets.Of(module, part.TargetEntity)?.Entity.Model is { } there)
                {
                    pending.Enqueue(there);
                }
            }
        }

        return reached;
    }

    // The columns of the references typed by the keys they are really of, and the foreign keys to the targets that are
    // there.
    private static (List<ColumnDef>, List<PhysicalForeignKey>) Resolved(
        EntityModel model,
        CreateTableStatement lowered,
        IReadOnlyList<StateReference> references,
        ReferenceTargets referred,
        NamingConvention convention
    )
    {
        var columns = lowered.Columns.ToList();
        var foreignKeys = new List<PhysicalForeignKey>();

        foreach (var (member, frozen, target) in references)
        {
            var parts = referred.ColumnsOf(model, member, convention);
            var own = parts.Own();
            var isComposite = IsOfSeveralColumns(member, referred) || own.Count > 1;
            var hasKey = target is { Entity: var found } && EntityColumns.HasIdentity(found.Model);

            if (hasKey && target is { IsThere: true, Entity: var there })
            {
                foreignKeys.Add(ForeignKeyOf(model, member, parts, there, convention));
            }

            foreach (var part in own)
            {
                var at = columns.FindIndex(x => x.Name == part.Column);

                var was = !isComposite
                    ? frozen?.Type
                    : frozen?.Parts.FirstOrDefault(x => x.Referenced == part.Referenced)?.Type;

                if ((hasKey ? part.DslType : was) is { } type)
                {
                    columns[at] = columns[at] with { DslType = GoodbType.From(type) };
                }
            }
        }

        return (columns, foreignKeys);
    }

    private static PhysicalForeignKey ForeignKeyOf(
        EntityModel model,
        ReferenceModel member,
        IReadOnlyList<ReferenceColumn> parts,
        StateEntity target,
        NamingConvention convention
    )
    {
        var table = EntityTables.NameOf(model, convention);

        var definition = new ForeignKeyDef(
            ForeignKeys.NameOf(table, parts),
            new EquatableArray<ForeignKeyColumn>([
                .. parts.Select(x => new ForeignKeyColumn(x.Column, x.Referenced)),
            ]),
            TableRefOf(target, convention)
        );

        return new PhysicalForeignKey(
            member.Name,
            definition,
            target.Id,
            [.. EntityColumns.KeyMemberNames(target.Model).Union(member.Shared.Select(x => x.Part))]
        )
        {
            SharedMembers = [.. member.Shared.Select(x => x.Member)],
        };
    }

    // Of several over one column the database keeps one, the first.
    private static IEnumerable<ConstraintDef> UniquesOf(IEnumerable<KeptColumn> kept) =>
        kept.Where(x => x.Uniques.Count > 0)
            .Select(x => new ConstraintDef(
                ConstraintIrKind.Unique,
                [.. x.Parts.Select(part => part.Column)],
                null,
                x.Uniques[0]
            ));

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
        ReferenceTargets referred,
        NamingConvention convention
    )
    {
        var members = EntityColumns.ConstraintMembers(model, referred, convention);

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
        StandInKey key,
        IEnumerable<EntityModel> referring
    )
    {
        if (target is not null && EntityColumns.HasIdentity(target))
        {
            return DeclarationRules.KeyOnly(target, referring);
        }

        var empty = new EntityModel(
            name,
            new EquatableArray<PropertyModel>([]),
            new EquatableArray<ReferenceModel>([])
        );

        return empty with
        {
            Properties = new EquatableArray<PropertyModel>([
                .. key.Parts.Select(x => new PropertyModel(
                    x.Name,
                    x.Type,
                    x.Type,
                    false,
                    IsPrimary: true,
                    false
                )
                {
                    NameOverride = x.Column,
                }),
            ]),
        };
    }

    private static TableRef TableRefOf(StateEntity entity, NamingConvention convention) =>
        EntityTables.Of(entity.Model, entity.Schema, convention);

    // A kept column is nullable and keeps the default that new rows had.
    private static IEnumerable<PhysicalColumn> Columns(
        KeptColumn kept,
        NamingConvention convention
    ) =>
        kept.Parts.Select(part =>
        {
            var member = new PropertyModel(
                kept.Member,
                part.Type,
                part.Type,
                IsNullable: true,
                IsPrimary: false,
                kept.IsConcurrency
            )
            {
                Default = kept.Default,
            };

            var definition = new ColumnDef(
                part.Column,
                GoodbType.From(part.Type),
                NotNull: false,
                PrimaryKey: false,
                ColumnDefaults.Of(member),
                kept.Member
            );

            return new PhysicalColumn(kept.Member, definition, part.Referenced);
        });

    // What is known of the key of a target that is not there: that of the columns of a kept reference.
    private sealed record StandInKey(IReadOnlyList<(string Name, string Column, string Type)> Parts)
    {
        public static StandInKey Unknown { get; } = new([("id", "id", "Uuid")]);

        public static StandInKey Of(KeptColumn? frozen)
        {
            if (frozen is null)
            {
                return Unknown;
            }

            if (frozen.More.Count == 0)
            {
                return new([("id", "id", frozen.Type)]);
            }

            return new([.. frozen.Parts.Select(x => (x.Suffix, x.Referenced, x.Type))]);
        }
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

        /// <summary>The session values of its module (041), which its policy and defaults read.</summary>
        public EquatableArray<SessionValueModel> Sessions { get; init; } = new([]);
    }

    // What a reference means: an entity of its module, as it is now or else as it comes later.
    private sealed class Targets(
        IReadOnlyList<StateEntity> now,
        IEnumerable<SchemaState> later,
        NamingConvention convention
    )
    {
        public (StateEntity Entity, bool IsThere)? Of(string module, string name)
        {
            if (Among(now, module, name) is { } here)
            {
                return (here, true);
            }

            foreach (var state in later)
            {
                if (Among([.. EntitiesOf(state, convention)], module, name) is { } coming)
                {
                    return (coming, false);
                }
            }

            // On its way to another module, to which its referrers follow before the migration ends.
            return now.FirstOrDefault(x => x.Model.Name == name) is { } elsewhere
                ? (elsewhere, true)
                : null;
        }

        private static StateEntity? Among(
            IReadOnlyList<StateEntity> entities,
            string module,
            string name
        ) => entities.FirstOrDefault(x => x.Module == module && x.Model.Name == name);
    }
}
