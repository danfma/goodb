using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Parsing.Types;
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
    ) => TablesOf(state, later, convention, areExternal: false);

    /// <summary>
    /// The tables of the external entities of a state, as their declarations say they are (049). No statement is written
    /// of them: they are what a database is looked at for.
    /// </summary>
    public static IReadOnlyList<PhysicalTable> ExternalTablesOf(
        SchemaState state,
        NamingConvention convention
    ) => TablesOf(state, [], convention, areExternal: true);

    /// <summary>
    /// The identities of the entities whose tables a step of the migrations makes or changes: those that they manage
    /// after it and did not manage as they are before it.
    /// </summary>
    public static IEnumerable<int> ShapedBetween(
        SchemaState before,
        SchemaState after,
        NamingConvention convention
    )
    {
        var unchanged = ManagedIn(before, convention).ToHashSet();

        return ManagedIn(after, convention).Where(x => !unchanged.Contains(x)).Select(x => x.Id);
    }

    private static IEnumerable<(int Id, EntityModel Model)> ManagedIn(
        SchemaState state,
        NamingConvention convention
    ) => EntitiesOf(state, convention).Where(x => !x.Model.IsExternal).Select(x => (x.Id, x.Model));

    // The table of an external entity is there for what refers to it, and nothing is done to it (049).
    private static IReadOnlyList<PhysicalTable> TablesOf(
        SchemaState state,
        IEnumerable<SchemaState> later,
        NamingConvention convention,
        bool areExternal
    )
    {
        var now = EntitiesOf(state, convention).ToList();
        var targets = new Targets(now, state.Targets, later, convention);
        var kept = state.Columns.ToLookup(x => (x.Module, x.Entity));

        return
        [
            .. now.Where(x => x.Model.IsExternal == areExternal)
                .Select(x =>
                    TableOf(x, targets, kept[(x.Module, x.Model.Name)], convention, state.Database)
                ),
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

            var functions = new DeclaredFunctions(module.ModuleName, state.Function);

            foreach (var entity in module.Entities.Where(x => !x.IsTemplate))
            {
                var placed = Placed(entity, module.ModuleName, module.ModuleSchema);

                yield return new StateEntity(
                    ids[(module.ModuleName, entity.Name)],
                    module.ModuleName,
                    schema,
                    placed,
                    KeptReferences: null
                )
                {
                    Sessions = module.Sessions,
                    Functions = functions,
                };

                foreach (
                    var table in CollectionTablesOf(
                        ids[(module.ModuleName, entity.Name)],
                        module.ModuleName,
                        schema,
                        placed,
                        functions
                    )
                )
                {
                    yield return table;
                }
            }
        }

        foreach (var kept in state.Entities)
        {
            var written =
                state.Modules.FirstOrDefault(x => x.ModuleName == kept.Module)?.ModuleSchema
                ?? state.KeptModules.FirstOrDefault(x => x.Name == kept.Module)?.Schema;

            var schema = EntityTables.SchemaOf(kept.Module, written, convention);
            var placed = Placed(kept.Entity, kept.Module, written);
            var functions = new DeclaredFunctions(kept.Module, state.Function);

            yield return new StateEntity(kept.Id, kept.Module, schema, placed, kept.References)
            {
                Sessions =
                    state.Modules.FirstOrDefault(x => x.ModuleName == kept.Module)?.Sessions
                    ?? state.KeptModules.FirstOrDefault(x => x.Name == kept.Module)?.Sessions
                    ?? new([]),
                Functions = functions,
            };

            // What a kept entity has in tables of its own stays as it is.
            foreach (
                var table in CollectionTablesOf(kept.Id, kept.Module, schema, placed, functions)
            )
            {
                yield return table;
            }
        }
    }

    // The model with where it is, and each target with the module that its name is written of.
    private static EntityModel Placed(EntityModel model, string module, string? schema) =>
        model with
        {
            Module = module,
            ModuleSchema = schema,
            References = new EquatableArray<ReferenceModel>([
                .. model.References.Select(x =>
                {
                    var written = QualifiedTypeName.Parse(x.TargetEntity);

                    return x with
                    {
                        TargetEntity = written.Name,
                        TargetModule = written.Module ?? x.TargetModule ?? module,
                    };
                }),
            ]),
        };

    private static IEnumerable<StateEntity> CollectionTablesOf(
        int ownerId,
        string module,
        string schema,
        EntityModel owner,
        DeclaredFunctions functions
    ) =>
        owner.Collections.Select(x => new StateEntity(
            x.Serial,
            module,
            schema,
            CollectionTables.Of(owner, x),
            KeptReferences: null
        )
        {
            OwnerId = ownerId,
            Functions = functions,
        });

    private static PhysicalTable TableOf(
        StateEntity entity,
        Targets targets,
        IEnumerable<KeptColumn> keptColumns,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var model = Complete(entity.Model);
        var references = ReferencesOf(entity, model, targets);
        var declaredHere = DeclaredWith(model, references, targets, convention);

        var referred = entity.KeptReferences is { } left
            ? KeptColumns.TargetsOf(declaredHere, left)
            : ReferenceTargets.Of(declaredHere);

        var lowered = TableLowering.BuildCreateTable(
            WithoutUnready(model, referred, convention, database),
            entity.Schema,
            convention,
            referred,
            entity.Sessions,
            entity.Functions
        );

        var (columns, foreignKeys, awaited) = Resolved(
            model,
            lowered,
            references,
            referred,
            convention
        );

        var (declaredKeys, awaitedKeys) = DeclaredKeys(
            entity,
            model,
            declaredHere,
            targets,
            convention
        );

        var held = PartsOf(model, references, targets, referred, convention);

        var declared = lowered with
        {
            Columns = columns,
            ForeignKeys = null,
            Entity = $"{entity.Module}.{model.Name}",
        };

        var kept = keptColumns.ToList();

        var table = new PhysicalTable(
            entity.Id,
            entity.Module,
            declared,
            [
                .. columns.Select(x =>
                    held.TryGetValue(x.Name, out var part)
                        ? new PhysicalColumn(x.Member!, x, part.Part) { Path = part.Path }
                        : new PhysicalColumn(x.Member!, x)
                ),
                .. kept.SelectMany(x => Columns(x, convention, entity.Functions)),
            ],
            [.. FoldedConstraints.DeclaredBy(declared), .. UniquesOf(kept)],
            entity.IsKept
                ? new HashSet<string>()
                : references
                    .Select(x => x.Member)
                    .Where(x => HasWhatItRefersTo(model, x, referred, convention))
                    .Select(x => x.Name)
                    .ToHashSet(),
            [.. foreignKeys, .. declaredKeys]
        )
        {
            EntityId = entity.OwnerId ?? entity.Id,
            IndexName = x =>
                IndexDefinitions.NameOf(model, x, declared.Table.Name, referred, convention),
            AwaitedForeignKeys = entity.IsKept ? [] : [.. awaited, .. awaitedKeys],
        };

        // The reference of an item to its owner is named after the owner, which a rename of the owner is not to
        // make another member (048).
        return model.CollectionOwner is { } owner
            ? table.WithMember(CollectionTables.BackReferenceName(owner), "$owner")
            : table;
    }

    // The keys that no reference declares, those whose target comes later apart. One that names what is not there yet,
    // or whose columns have no 'unique' yet, is not there at this point.
    private static (List<PhysicalForeignKey>, List<PhysicalForeignKey>) DeclaredKeys(
        StateEntity entity,
        EntityModel model,
        IReadOnlyList<EntityModel> declaredHere,
        Targets targets,
        NamingConvention convention
    )
    {
        var there = new List<PhysicalForeignKey>();
        var awaited = new List<PhysicalForeignKey>();

        foreach (var key in model.ForeignKeys)
        {
            var name = QualifiedEntityName.From(
                key.TargetModule ?? entity.Module,
                key.TargetEntity
            );

            if (
                targets.Named(name) is { } found
                && DeclaredKey(entity, model, key, found.Entity, declaredHere, targets, convention)
                    is { } foreignKey
            )
            {
                (found.IsThere ? there : awaited).Add(foreignKey);
            }
        }

        return (there, awaited);
    }

    private static PhysicalForeignKey? DeclaredKey(
        StateEntity entity,
        EntityModel model,
        ForeignKeyModel key,
        StateEntity target,
        IReadOnlyList<EntityModel> declaredHere,
        Targets targets,
        NamingConvention convention
    )
    {
        var referred = Complete(target.Model);

        // The whole target first: a stand-in for it may lack a member that the key names.
        var read = ReferenceTargets.Of([
            referred,
            .. DeclaredWith(referred, ReferencesOf(target, referred, targets), targets, convention),
            .. declaredHere,
        ]);

        if (
            ForeignKeySides.Of(model, key, read, convention) is not var (_, _, other)
            || !ForeignKeySides.IsKey(referred, other, read, convention)
            || ForeignKeySides.Definition(model, key, read, entity.Schema, convention)
                is not { } definition
        )
        {
            return null;
        }

        definition = definition with { References = TableRefOf(target, convention) };

        var pairs = string.Join(",", definition.Columns.Select(x => $"{x.Column}>{x.Referenced}"));

        var targetMembers =
            key.TargetMembers.Count == 0
                ? EntityColumns.KeyMemberNames(target.Model)
                : key.TargetMembers.Select(x => PartName.MemberOf(x.Name));

        return new PhysicalForeignKey(
            $"@{target.Id}({pairs})",
            definition,
            target.Id,
            [.. targetMembers]
        )
        {
            SharedMembers = key.Held is { } held
                ? [held.Member]
                : [.. key.Members.Select(x => PartName.MemberOf(x.Name)).Distinct()],
        };
    }

    // The part of the key that each column of a reference to a key of several holds, by the column.
    private static Dictionary<string, (string Part, EquatableArray<MemberKey> Path)> PartsOf(
        EntityModel model,
        IReadOnlyList<StateReference> references,
        Targets targets,
        ReferenceTargets referred,
        NamingConvention convention
    ) =>
        references
            .Where(x => IsPartOfAKey(x, referred))
            .Select(x => (x.Target, Columns: referred.ColumnsOf(model, x.Member, convention).Own()))
            .SelectMany(x =>
                x.Columns.Select(column =>
                    (
                        column.Column,
                        column.Referenced,
                        Path: MembersAlong(x.Target?.Entity, column.Path, targets)
                    )
                )
            )
            .ToDictionary(x => x.Column, x => (x.Referenced, x.Path));

    // Whether what a reference holds is part of a key of several columns, whatever of it the owner shares.
    private static bool IsPartOfAKey(StateReference reference, ReferenceTargets referred) =>
        reference.Frozen is { } kept
            ? kept.Referenced.Length > 0
            : referred.Target(reference.Member) is { } target
                && EntityColumns.HasCompositeKey(target);

    // Whether the target has the constraint over what a reference shares of it, which a migration may take away before
    // the reference goes, or give later: without it there is no foreign key.
    private static bool HasWhatItRefersTo(
        EntityModel model,
        ReferenceModel member,
        ReferenceTargets referred,
        NamingConvention convention
    ) =>
        referred.SharedProblemOf(model, member, convention)
            is not { Kind: SharedProblemKind.NoUnique };

    // Each member of the path in the entity that has it; none when an entity of the path is not there.
    private static EquatableArray<MemberKey> MembersAlong(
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
            entity = next is null ? null : targets.Of(entity.Name, next)?.Entity;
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
                    entity.IsKept ? null : targets.Of(entity.Name, x)
                )),
        ];

    // The model with what its references are lowered against: one stand-in for each name, enough to type the columns,
    // which are then set from what they really are. A composite key may hold references, whose targets are followed.
    private static List<EntityModel> DeclaredWith(
        EntityModel model,
        IReadOnlyList<StateReference> references,
        Targets targets,
        NamingConvention convention
    )
    {
        // In the middle of a migration an entity may refer to itself before it has a key, as when the key itself
        // becomes that reference and a later statement drops the entity.
        var hasKey = EntityColumns.HasIdentity(model);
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
        Targets targets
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

    // The columns of the references typed by the keys they are really of, and the foreign keys to the targets that are
    // there.
    private static (List<ColumnDef>, List<PhysicalForeignKey>, List<PhysicalForeignKey>) Resolved(
        EntityModel model,
        CreateTableStatement lowered,
        IReadOnlyList<StateReference> references,
        ReferenceTargets referred,
        NamingConvention convention
    )
    {
        var columns = lowered.Columns.ToList();
        var foreignKeys = new List<PhysicalForeignKey>();
        var awaited = new List<PhysicalForeignKey>();

        foreach (var reference in references)
        {
            var (member, frozen, target) = reference;
            var parts = referred.ColumnsOf(model, member, convention);
            var own = parts.Own();
            var isComposite = IsPartOfAKey(reference, referred) || own.Count > 1;
            var hasKey = target is { Entity: var found } && EntityColumns.HasIdentity(found.Model);

            if (
                hasKey
                && target is { Entity: var there, IsThere: var isThere }
                && HasWhatItRefersTo(model, member, referred, convention)
            )
            {
                (isThere ? foreignKeys : awaited).Add(
                    ForeignKeyOf(model, member, parts, there, convention)
                );
            }

            foreach (var part in own)
            {
                var at = columns.FindIndex(x => x.Name == part.Column);

                var was = !isComposite
                    ? frozen?.Parts.FirstOrDefault()
                    : frozen?.Parts.FirstOrDefault(x => x.Referenced == part.Referenced);

                if ((hasKey ? part.DslType : was?.Type) is { } type)
                {
                    columns[at] = columns[at] with
                    {
                        DslType = GoodbType.From(type),
                        ColumnType = hasKey ? part.ColumnType : was?.ColumnType,
                    };
                }
            }
        }

        return (columns, foreignKeys, awaited);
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

        var definition = ForeignKeys.DefinitionOf(
            model,
            table,
            member,
            parts,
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

    private static IEnumerable<ConstraintDef> UniquesOf(IEnumerable<KeptColumn> kept) =>
        kept.SelectMany(x =>
            x.Uniques.Select(name => new ConstraintDef(
                ConstraintIrKind.Unique,
                [.. x.Parts.Select(part => part.Column)],
                null,
                name
            ))
        );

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

    // Without the checks that do not type in the middle of a migration, as one over a member whose type a later
    // statement of the file takes it away with, and without what names a part that a reference does not have yet.
    private static EntityModel WithoutUnready(
        EntityModel model,
        ReferenceTargets referred,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var members = EntityColumns.ConstraintMembers(model, referred, convention);

        var named = EntityColumns.ColumnsByMember(
            model,
            x => referred.ColumnsOf(model, x, convention),
            convention
        );

        var typed = (
            model with
            {
                // The keys that no reference declares are made apart, each once it can be read.
                ForeignKeys = new EquatableArray<ForeignKeyModel>([]),
            }
        ).WithoutIndexes(x =>
            (x.Method is { } method && !IndexAccessMethod.Exists(method))
            || (
                x.Where is not null
                && CheckDefinition.ConditionOfIndex(
                    x,
                    model.Name,
                    members,
                    convention,
                    database,
                    []
                )
                    is null
            )
        );

        return typed.WithoutConstraints(
            (constraint, _) =>
                constraint.Targets.Any(x => !named.ContainsKey(x))
                || constraint.Check is not null
                    && CheckDefinition.Condition(
                        constraint,
                        model.Name,
                        members,
                        convention,
                        database,
                        []
                    )
                        is null
        );
    }

    private static EntityModel StandIn(
        ReferenceModel member,
        EntityModel? target,
        KeptColumn? frozen,
        IEnumerable<EntityModel> referring
    ) =>
        target is not null && EntityColumns.HasIdentity(target)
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

    private static TableRef TableRefOf(StateEntity entity, NamingConvention convention) =>
        EntityTables.Of(entity.Model, entity.Schema, convention);

    // A kept column is nullable and keeps the default that new rows had.
    private static IEnumerable<PhysicalColumn> Columns(
        KeptColumn kept,
        NamingConvention convention,
        DeclaredFunctions functions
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
                Place = ValueCollectionType.StorageOfColumnType(part.Type),
            };

            var definition = new ColumnDef(
                part.Column,
                GoodbType.From(part.Type),
                NotNull: false,
                PrimaryKey: false,
                ColumnDefaults.Of(member),
                kept.Member
            )
            {
                ColumnType = part.ColumnType,
                CallDefault = functions.CallOf(member),
            };

            return new PhysicalColumn(kept.Member, definition, part.Referenced);
        });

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
        /// <summary>For the table of a collection, the entity that has it (048).</summary>
        public int? OwnerId { get; init; }

        public bool IsKept => KeptReferences is not null;

        public QualifiedEntityName Name => QualifiedEntityName.From(Module, Model.Name);

        /// <summary>The session values of its module (041), which its policy and defaults read.</summary>
        public EquatableArray<SessionValueModel> Sessions { get; init; } = new([]);

        /// <summary>The functions that its defaults call (066, 072).</summary>
        public required DeclaredFunctions Functions { get; init; }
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

            return Named(
                QualifiedEntityName.From(
                    reference.TargetModule ?? owner.Module,
                    reference.TargetEntity
                )
            );
        }

        /// <summary>The entity of that name, as it is now or as it comes later.</summary>
        public (StateEntity Entity, bool IsThere)? Named(QualifiedEntityName awaited)
        {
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
