using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>What the migrations give, as <c>create</c> reads it: the live shapes, and what is kept.</summary>
internal sealed class ReplayedSchema(SchemaState state, NamingConvention convention)
{
    public SchemaShape Live { get; } = SchemaShape.Of(state.Modules, convention);

    public IReadOnlyList<KeptEntity> KeptEntities => state.Entities;

    public bool IsKeptModule(string module) => state.KeptModules.Any(x => x.Name == module);

    /// <summary>The database schema that <c>@schema</c> gave a module, live or kept.</summary>
    public string? AnnotatedSchemaOf(string module) =>
        Live.Module(module)?.Annotated
        ?? state.KeptModules.FirstOrDefault(x => x.Name == module)?.Schema;

    public KeptEntity? Kept(string module, string name) =>
        state.Entities.FirstOrDefault(x => x.Module == module && x.Entity.Name == name);

    /// <summary>The columns of members that were kept, one by one, in an entity.</summary>
    public IReadOnlyList<KeptColumn> KeptColumnsOf(string module, string entity) =>
        [.. state.Columns.Where(x => x.Module == module && x.Entity == entity)];

    /// <summary>
    /// The shape of a kept entity, as <c>restore entity</c> brings it back into a module of that database schema. A
    /// reference to an entity that was dropped is left out of it.
    /// </summary>
    public EntityShape ShapeOf(KeptEntity kept, string moduleSchema)
    {
        var gone = kept
            .References.Where(x => x.Target!.Entity is null)
            .Select(x => x.Member)
            .ToHashSet();

        var model = kept.Entity with
        {
            References = new EquatableArray<ReferenceModel>([
                .. kept.Entity.References.Where(x => !gone.Contains(x.Name)),
            ]),
            Constraints = new EquatableArray<ConstraintModel>([
                .. kept.Entity.Constraints.Where(x => !x.Targets.Any(gone.Contains)),
            ]),
        };

        IReadOnlyList<EntityModel> declared =
        [
            .. state.Modules.Where(x => x.ModuleName == kept.Module).SelectMany(x => x.Entities),
            .. state.Entities.Where(x => x.Module == kept.Module).Select(x => x.Entity),
        ];

        return EntityShapes.Of(model, kept.Module, moduleSchema, declared, convention);
    }

    /// <summary>A live module as it is once it has the database schema that the project gives it.</summary>
    public ModuleShape Moved(ModuleShape module, ModuleShape? project)
    {
        if (
            project is null
            || project.DatabaseSchema == module.DatabaseSchema
            || (project.Entities.Count == 0 && project.Annotated is null)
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
}
