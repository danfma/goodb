using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.Migrations.Authoring.Matching;

/// <summary>What the migrations give, as <c>create</c> reads it: the live shapes, and what is kept.</summary>
internal sealed class ReplayedSchema(
    SchemaState state,
    NamingConvention convention,
    TargetDatabase target
)
{
    // Each module with the module of the target of each reference (049).
    private readonly IReadOnlyList<SchemaModel> _linked = SchemaLinker.Link(
        state.Modules,
        convention,
        target
    );

    /// <summary>The databases of the project (077).</summary>
    public TargetDatabase Target => target;

    public SchemaShape Live { get; } = SchemaShape.Of(state.Modules, convention, target);

    public IReadOnlyList<KeptEntity> KeptEntities => state.Entities;

    /// <summary>The columns of members that were kept one by one, in every entity.</summary>
    public IReadOnlyList<KeptColumn> KeptColumns => state.Columns;

    public bool IsKeptModule(string module) => state.KeptModules.Any(x => x.Name == module);

    /// <summary>The database schema that <c>@schema</c> gave a module, live or kept.</summary>
    public string? AnnotatedSchemaOf(string module) =>
        Live.Module(module)?.Annotated
        ?? state.KeptModules.FirstOrDefault(x => x.Name == module)?.Schema;

    public KeptEntity? Kept(string module, string name) =>
        state.Entities.FirstOrDefault(x => x.Module == module && x.Entity.Name == name);

    /// <summary>The session values of a module, live or kept (041).</summary>
    public IReadOnlyList<SessionValueModel> SessionsOf(string module) =>
        Live.Module(module)?.Sessions
        ?? state.KeptModules.FirstOrDefault(x => x.Name == module)?.Sessions
        ?? (IReadOnlyList<SessionValueModel>)[];

    /// <summary>The session values that an entity of the module may read, live or kept (123).</summary>
    public IReadOnlyList<SessionValueModel> SessionsSeenBy(string module) =>
        state.SessionsSeenBy(module);

    /// <summary>The functions of a module, live or kept (066).</summary>
    public IReadOnlyList<DatabaseFunction> FunctionsOf(string module) =>
        Live.Module(module)?.Functions
        ?? state.KeptModules.FirstOrDefault(x => x.Name == module)?.Functions
        ?? (IReadOnlyList<DatabaseFunction>)[];

    /// <summary>
    /// What calls the function in any module, live or kept (066, 072, 101, 099): a default before an index, and
    /// that before a view. None when nothing does.
    /// </summary>
    public FunctionCaller? CallerOf(string module, string function) =>
        LiveCallers()
            .Concat(state.Entities.SelectMany(x => CallersOf(x.Module, x.Entity)))
            .Concat(state.Columns.SelectMany(CallersOf))
            .Where(x => x.IsCallOf(module, function))
            .OrderBy(x =>
                x.Place switch
                {
                    CallPlace.View => 2,
                    CallPlace.Index => 1,
                    _ => 0,
                }
            )
            .Select(x => (FunctionCaller?)x)
            .FirstOrDefault();

    public bool Calls(string module, string function) => CallerOf(module, function) is not null;

    /// <summary>Whether a view, or a member or an index of a live entity, calls that function.</summary>
    public bool IsCalledByLiveMember(string module, string function) =>
        LiveCallers().Any(x => x.Place != CallPlace.KeptColumn && x.IsCallOf(module, function));

    /// <summary>Whether restoring a kept entity brings back a member or an index that calls it.</summary>
    public bool IsCalledByMember(KeptEntity restored, string module, string function) =>
        CallersIn(restored)
            .Any(x => x.Place != CallPlace.KeptColumn && x.IsCallOf(module, function));

    /// <summary>What calls a function of that module in the live entities and in the views (072).</summary>
    public IEnumerable<FunctionCaller> CallersOf(string module) =>
        LiveCallers().Where(x => x.Module == module);

    /// <summary>Those that restoring a kept entity brings back.</summary>
    public IEnumerable<FunctionCaller> CallersOf(string module, KeptEntity restored) =>
        CallersIn(restored).Where(x => x.Module == module);

    /// <summary>The modules whose functions a kept entity calls or whose session values it reads, which its restoring needs.</summary>
    public IEnumerable<string> ModulesCalledBy(KeptEntity kept) =>
        CallersIn(kept)
            .Select(x => x.Module)
            .Concat(SessionReads.Of(kept.Entity).Select(x => x.Module).OfType<string>());

    // A kept entity has its members and indexes, and the columns that stayed of those that had left before.
    private IEnumerable<FunctionCaller> CallersIn(KeptEntity kept) =>
        CallersOf(kept.Module, kept.Entity)
            .Concat(KeptColumnsOf(kept.Module, kept.Entity.Name).SelectMany(CallersOf));

    // Those of the live entities: their members, their indexes and the columns that stay of members that left. And the views.
    private IEnumerable<FunctionCaller> LiveCallers() =>
        state
            .Modules.SelectMany(x => x.Entities.SelectMany(y => CallersOf(x.ModuleName, y)))
            .Concat(
                state
                    .Columns.Where(x => Live.Entity(x.Module, x.Entity) is not null)
                    .SelectMany(CallersOf)
            )
            .Concat(Live.Views.SelectMany(CallersOf));

    private static IEnumerable<FunctionCaller> CallersOf(ViewShape view) =>
        view.Calls.Select(x => new FunctionCaller(
            QualifiedEntityName.From(view.Module, view.Name),
            CallPlace.View,
            view.Name,
            x.Module,
            x.Function
        ));

    private static IEnumerable<FunctionCaller> CallersOf(string module, EntityModel entity)
    {
        var name = QualifiedEntityName.From(module, entity.Name);

        return entity
            .Properties.Where(x => x.Default?.Function is not null)
            .Select(x => new FunctionCaller(
                name,
                CallPlace.Member,
                x.Name,
                x.Default!.FunctionModule(module),
                x.Default.Function!
            ))
            .Concat(
                entity.Properties.SelectMany(x =>
                    (x.Kept?.Calls ?? [])
                        .Where(y => y.IsOfTheDatabase)
                        .Select(y => new FunctionCaller(
                            name,
                            CallPlace.Computed,
                            x.Name,
                            y.Library ?? module,
                            y.Name
                        ))
                )
            )
            .Concat(
                entity
                    .Indexes.SelectMany(x => x.Members)
                    .SelectMany(x =>
                        x.Calls.Where(y => y.IsOfTheDatabase)
                            .Select(y => new FunctionCaller(
                                name,
                                CallPlace.Index,
                                x.Name,
                                y.Library ?? module,
                                y.Name
                            ))
                    )
            );
    }

    private static IEnumerable<FunctionCaller> CallersOf(KeptColumn column) =>
        column.Default?.Function is { } function
            ?
            [
                new FunctionCaller(
                    QualifiedEntityName.From(column.Module, column.Entity),
                    CallPlace.KeptColumn,
                    column.Member,
                    column.Default.FunctionModule(column.Module),
                    function
                ),
            ]
            : [];

    /// <summary>Whether a live entity or a kept one, of any module, reads the session value of that one.</summary>
    public bool Reads(string module, string session)
    {
        var value = SessionName.InModule(module, session);

        return state
            .Modules.SelectMany(x => x.Entities.Select(y => (Module: x.ModuleName, Entity: y)))
            .Concat(state.Entities.Select(x => (x.Module, x.Entity)))
            .Any(x => x.Entity.Reads(x.Module, value));
    }

    /// <summary>The columns of members that were kept, one by one, in an entity.</summary>
    public IReadOnlyList<KeptColumn> KeptColumnsOf(string module, string entity) =>
        [.. state.Columns.Where(x => x.Module == module && x.Entity == entity)];

    /// <summary>
    /// The shape of a kept entity, as <c>restore entity</c> brings it back into a module of that database schema. A
    /// reference to an entity that was dropped is left out of it.
    /// </summary>
    public EntityShape ShapeOf(KeptEntity kept, string moduleSchema)
    {
        var targets = ReferenceTargets.Of(Keyed(ReachedFrom(kept.Module), kept));

        return EntityShapes.Of(
            WithoutPartsThatLeft(Placed(kept), targets),
            kept.Module,
            moduleSchema,
            targets,
            convention,
            state.SessionsSeenBy(kept.Module),
            new DeclaredFunctions(kept.Module, state.Function),
            target
        );
    }

    /// <summary>
    /// The names that the table of a kept entity has for its keys and its indexes: they are of the columns that its
    /// references had when it was kept, whatever their targets have now.
    /// </summary>
    public (IReadOnlyList<string> Keys, IReadOnlyList<string> Indexes) NamesKeptBy(KeptEntity kept)
    {
        var entity = kept.Entity;
        var table = EntityTables.NameOf(entity, convention);

        var targets = SourceGeneration.Replay.KeptColumns.TargetsOf(
            ReachedFrom(kept.Module),
            kept.References,
            kept.Shared
        );

        return (
            [
                .. entity
                    .Constrained()
                    .Where(x =>
                        x.Constraint.Kind is ConstraintKind.Primary or ConstraintKind.Unique
                    )
                    .Select(x => entity.NameOf(x.Constraint, x.Owner, targets, convention)),
            ],
            [
                .. entity
                    .Indexes.Select(x =>
                        IndexDefinitions.NameOf(entity, x, table, targets, convention)
                    )
                    .OfType<string>(),
            ]
        );
    }

    // The key of a target may have changed since the entity was kept, and a constraint may name a part that it has no more.
    private EntityModel WithoutPartsThatLeft(EntityModel entity, ReferenceTargets targets)
    {
        var named = EntityColumns.ColumnsByMember(
            entity,
            x => targets.ColumnsOf(entity, x, convention),
            convention
        );

        // What follows a member that is no reference is a part of a date or of a time.
        bool IsThere(string part) =>
            named.ContainsKey(part)
            || entity.Properties.Any(x => x.Name == PartName.MemberOf(part));

        return entity
            .WithoutIndexes(x => !x.NamedParts.All(IsThere))
            .WithoutConstraints((constraint, _) => !constraint.NamedParts.All(IsThere));
    }

    // What a kept reference holds is what its columns say. A target of it that has no key that can be held at this
    // point, itself or in what its key refers to, is given that of the columns: the reference is still known to be there.
    private IReadOnlyList<EntityModel> Keyed(IReadOnlyList<EntityModel> declared, KeptEntity kept)
    {
        var targets = ReferenceTargets.Of(declared);

        return
        [
            .. declared.Select(target =>
                !CanBeHeld(target, targets)
                && kept.References.FirstOrDefault(x =>
                    x.Target?.Entity == QualifiedEntityName.From(target.Module!, target.Name)
                )
                    is { } column
                    ? KeptKeys.WithKeyOf(target, column)
                    : target
            ),
        ];
    }

    /// <summary>Whether an entity of the module has a key that a reference to it can hold.</summary>
    public bool HasKey(string module, string entity)
    {
        var targets = ReferenceTargets.Of(ReachedFrom(module));

        return targets.Entities.FirstOrDefault(x => x.Name == entity && x.Module == module)
                is { } target
            && CanBeHeld(target, targets);
    }

    private bool CanBeHeld(EntityModel target, ReferenceTargets targets) =>
        targets.KeyOf(target, convention).Problem == KeyProblem.None;

    // Those of the module first, and then those of the others, which a reference may reach (049).
    private IReadOnlyList<EntityModel> ReachedFrom(string module) =>
        [
            .. OwnOf(module),
            .. _linked
                .Select(x => x.ModuleName)
                .Concat(state.Entities.Select(x => x.Module))
                .Distinct()
                .Where(x => x != module)
                .SelectMany(OwnOf),
        ];

    // The live entities first: a kept one of a name stays behind a live one.
    private IEnumerable<EntityModel> OwnOf(string module) =>
        _linked
            .Where(x => x.ModuleName == module)
            .SelectMany(x => x.Entities)
            .Concat(state.Entities.Where(x => x.Module == module).Select(Placed));

    /// <summary>A live module as it is once it has the database schema that the project gives it.</summary>
    public ModuleShape Moved(ModuleShape module, ModuleShape? project)
    {
        if (
            project is null
            || project.DatabaseSchema == module.DatabaseSchema
            || !project.IsDeclared
        )
        {
            return module;
        }

        // With the others, as the live ones are read: it names what they declare (049, 101).
        var moved = state.Modules.Select(x =>
            x.ModuleName == module.Name ? x with { ModuleSchema = project.Annotated } : x
        );

        return SchemaShape.Of(moved, convention, target).Module(module.Name)!;
    }

    /// <summary>The database schema that a module has, whatever its entities are.</summary>
    public string SchemaOf(string module) =>
        EntityTables.SchemaOf(module, AnnotatedSchemaOf(module), convention);

    // A kept entity with where it is and where each of its targets is, as the linker has it for a live one. What a
    // reference refers to is what its column says, by the name that the entity has now.
    private static EntityModel Placed(KeptEntity kept)
    {
        var entity = WithoutGone(kept);
        var targets = TargetsOf(kept).ToDictionary(x => x.Member, x => x.Target.Entity);

        return entity with
        {
            Module = kept.Module,
            References = new EquatableArray<ReferenceModel>([
                .. entity.References.Select(x =>
                    targets.TryGetValue(x.Name, out var written) && written is not null
                        ? To(QualifiedEntityName.Parse(written), x)
                        : x
                ),
            ]),
        };
    }

    // What each reference of a kept entity referred to, with a column of its own or without one.
    private static IEnumerable<(string Member, KeptTarget Target)> TargetsOf(KeptEntity kept) =>
        kept
            .References.Select(x => (x.Member, x.Target!))
            .Concat(kept.Shared.Select(x => (x.Key, x.Value.Target)));

    private static ReferenceModel To(QualifiedEntityName target, ReferenceModel reference) =>
        reference with
        {
            TargetEntity = target.Entity,
            TargetModule = target.Module,
        };

    // A kept entity without its references to entities that were dropped: a new one of the name is not what they mean,
    // and a key that has one of them can be held no more.
    private static EntityModel WithoutGone(KeptEntity kept)
    {
        var gone = TargetsOf(kept)
            .Where(x => x.Target.Entity is null)
            .Select(x => x.Member)
            .ToHashSet();

        return kept.Entity with
        {
            References = new EquatableArray<ReferenceModel>([
                .. kept.Entity.References.Where(x => !gone.Contains(x.Name)),
            ]),
            Constraints = new EquatableArray<ConstraintModel>([
                .. kept.Entity.Constraints.Where(x =>
                    !x.Targets.Select(PartName.MemberOf).Any(gone.Contains)
                ),
            ]),
            Indexes = new EquatableArray<IndexModel>([
                .. kept.Entity.Indexes.Where(x => !x.NamedMembers.Any(gone.Contains)),
            ]),
        };
    }
}
