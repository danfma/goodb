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
internal sealed class ReplayedSchema(SchemaState state, NamingConvention convention)
{
    // Each module with the module of the target of each reference (049).
    private readonly IReadOnlyList<SchemaModel> _linked = SchemaLinker.Link(
        state.Modules,
        convention
    );

    public SchemaShape Live { get; } = SchemaShape.Of(state.Modules, convention);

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

    /// <summary>The functions of a module, live or kept (066).</summary>
    public IReadOnlyList<DatabaseFunction> FunctionsOf(string module) =>
        Live.Module(module)?.Functions
        ?? state.KeptModules.FirstOrDefault(x => x.Name == module)?.Functions
        ?? (IReadOnlyList<DatabaseFunction>)[];

    /// <summary>Whether a default of the module, live or kept, calls the function (066).</summary>
    public bool Calls(string module, string function) =>
        DeclaredIn(module)
            .SelectMany(x => x.Properties)
            .Select(x => x.Default)
            .Concat(state.Columns.Where(x => x.Module == module).Select(x => x.Default))
            .Any(x => x?.Function == function);

    /// <summary>Whether a live entity or a kept one of the module reads the session value.</summary>
    public bool Reads(string module, string session) =>
        DeclaredIn(module).Any(x => x.Reads(session));

    /// <summary>The columns of members that were kept, one by one, in an entity.</summary>
    public IReadOnlyList<KeptColumn> KeptColumnsOf(string module, string entity) =>
        [.. state.Columns.Where(x => x.Module == module && x.Entity == entity)];

    /// <summary>
    /// The shape of a kept entity, as <c>restore entity</c> brings it back into a module of that database schema. A
    /// reference to an entity that was dropped is left out of it.
    /// </summary>
    public EntityShape ShapeOf(KeptEntity kept, string moduleSchema)
    {
        var declared = Keyed(DeclaredIn(kept.Module), kept);

        return EntityShapes.Of(
            WithoutGone(kept),
            kept.Module,
            moduleSchema,
            ReferenceTargets.Of(declared),
            convention,
            SessionsOf(kept.Module),
            new DeclaredFunctions(kept.Module, FunctionsOf(kept.Module))
        );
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
                && kept.References.FirstOrDefault(x => IsOf(x, target)) is { } column
                    ? KeptKeys.WithKeyOf(target, column)
                    : target
            ),
        ];
    }

    private static bool IsOf(KeptColumn reference, EntityModel target) =>
        reference.Target?.HasNameOf(QualifiedEntityName.From(target.Module!, target.Name)) == true;

    /// <summary>Whether an entity of the module has a key that a reference to it can hold.</summary>
    public bool HasKey(string module, string entity)
    {
        var targets = ReferenceTargets.Of(DeclaredIn(module));

        return targets.Entities.FirstOrDefault(x => x.Name == entity && x.Module == module)
                is { } target
            && CanBeHeld(target, targets);
    }

    private bool CanBeHeld(EntityModel target, ReferenceTargets targets) =>
        targets.KeyOf(target, convention).Problem == KeyProblem.None;

    // The live entities of the module first: a kept one of a name stays behind a live one. Then those of the other
    // modules, which a reference may reach.
    private IReadOnlyList<EntityModel> DeclaredIn(string module) =>
        [
            .. _linked.Where(x => x.ModuleName == module).SelectMany(x => x.Entities),
            .. state.Entities.Where(x => x.Module == module).Select(x => Placed(x)),
            .. _linked.Where(x => x.ModuleName != module).SelectMany(x => x.Entities),
            .. state.Entities.Where(x => x.Module != module).Select(x => Placed(x)),
        ];

    private static EntityModel Placed(KeptEntity kept) =>
        WithoutGone(kept) with
        {
            Module = kept.Module,
        };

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

        var model = state.Modules.First(x => x.ModuleName == module.Name);

        return ModuleShape.Of(model with { ModuleSchema = project.Annotated }, convention);
    }

    /// <summary>The database schema that a module has, whatever its entities are.</summary>
    public string SchemaOf(string module) =>
        EntityTables.SchemaOf(module, AnnotatedSchemaOf(module), convention);

    // A kept entity without its references to entities that were dropped: a new one of the name is not what they mean,
    // and a key that has one of them can be held no more.
    private static EntityModel WithoutGone(KeptEntity kept)
    {
        var gone = kept
            .References.Where(x => x.Target!.Entity is null)
            .Select(x => x.Member)
            .ToHashSet();

        return kept.Entity with
        {
            References = new EquatableArray<ReferenceModel>([
                .. kept.Entity.References.Where(x => !gone.Contains(x.Name)),
            ]),
            Constraints = new EquatableArray<ConstraintModel>([
                .. kept.Entity.Constraints.Where(x => !x.Targets.Any(gone.Contains)),
            ]),
        };
    }
}
