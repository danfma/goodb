using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>A schema as the database that it is: its modules and the shapes of its entities.</summary>
internal sealed record SchemaShape(IReadOnlyList<ModuleShape> Modules)
{
    public IEnumerable<EntityShape> Entities => Modules.SelectMany(x => x.Entities);

    public ModuleShape? Module(string name) => Modules.FirstOrDefault(x => x.Name == name);

    /// <summary>The functions that a default or an index of an entity calls, each with its module (072, 101).</summary>
    public IReadOnlyCollection<(string Module, string Name)> CalledFunctions =>
        Modules
            .SelectMany(module =>
                module
                    .Entities.SelectMany(x =>
                        x.Model.Properties.Select(y => y.Default?.Call)
                            .Concat(x.Model.Indexes.SelectMany(y => y.Members).Select(y => y.Call))
                    )
                    .Where(x => x is not null)
                    .Select(x => (x!.Library ?? module.Name, x.Name))
            )
            .ToHashSet();

    /// <summary>The entity of a name as it is written in <paramref name="module"/>.</summary>
    public EntityShape? Entity(string module, string written)
    {
        var name = QualifiedEntityName.Meant(module, written);

        return Module(name.Module)?.Entities.FirstOrDefault(x => x.Name == name.Entity);
    }

    /// <summary>The shape of models that passed the rules of a schema: those of a project, or a replayed schema.</summary>
    public static SchemaShape Of(
        IEnumerable<SchemaModel> modules,
        NamingConvention convention,
        TargetDatabase target = TargetDatabase.Every
    )
    {
        var linked = SchemaLinker.Link([.. modules], convention, target);

        return new SchemaShape([
            .. ModuleFunctions.Called(linked).Select(x => ModuleShape.Of(x, convention, target)),
        ])
        {
            Views = ViewShape.InOrder(linked, convention, target),
        };
    }

    /// <summary>The views of every module (099), each after those that it reads.</summary>
    public IReadOnlyList<ViewShape> Views { get; init; } = [];
}

/// <summary>A module and its entities.</summary>
/// <param name="Name">Its name.</param>
/// <param name="DatabaseSchema">The database schema of its tables.</param>
/// <param name="Annotated">What <c>@schema</c> gives it, or none.</param>
/// <param name="Entities">Its entities that have a table.</param>
internal sealed record ModuleShape(
    string Name,
    string DatabaseSchema,
    string? Annotated,
    IReadOnlyList<EntityShape> Entities
)
{
    /// <summary>Whether the schema says what the module is: an entity of it, or its database schema.</summary>
    public bool IsDeclared => Entities.Count > 0 || HasViews || Annotated is not null;

    /// <summary>Whether it declares a view (099), which has its database schema.</summary>
    public bool HasViews { get; init; }

    /// <summary>Its session values (041).</summary>
    public IReadOnlyList<SessionValueModel> Sessions { get; init; } = [];

    /// <summary>Its functions of the database (066).</summary>
    public IReadOnlyList<DatabaseFunction> Functions { get; init; } = [];

    /// <param name="module">A module that is linked to the others (049).</param>
    /// <param name="convention">The naming convention.</param>
    /// <param name="target">The databases that the schema runs on (077).</param>
    public static ModuleShape Of(
        SchemaModel module,
        NamingConvention convention,
        TargetDatabase target
    )
    {
        var schema = EntityTables.SchemaOf(module, convention);
        var targets = ReferenceTargets.Of(module.Reachable);

        return new ModuleShape(
            module.ModuleName,
            schema,
            module.ModuleSchema,
            [
                .. module
                    .Entities.Where(x => !x.IsTemplate)
                    .Select(x =>
                        EntityShapes.Of(
                            x,
                            module.ModuleName,
                            schema,
                            targets,
                            convention,
                            module.Sessions,
                            DeclaredFunctions.Of(module),
                            target
                        )
                    ),
            ]
        )
        {
            Sessions = module.Sessions,
            HasViews = module.Views.Count > 0,
            Functions = module.ModuleFunctions,
        };
    }
}
