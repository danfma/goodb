using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>A schema as the database that it is: its modules and the shapes of its entities.</summary>
/// <param name="Modules">The modules.</param>
/// <param name="Models">What they are the shapes of, before they are linked to each other. Only a shape that <see cref="Of"/> made has those of its modules.</param>
internal sealed record SchemaShape(
    IReadOnlyList<ModuleShape> Modules,
    IReadOnlyList<SchemaModel> Models
)
{
    public IEnumerable<EntityShape> Entities => Modules.SelectMany(x => x.Entities);

    /// <summary>The views of every module (099), each after those that it reads.</summary>
    public IReadOnlyList<ViewShape> Views { get; init; } = [];

    public ModuleShape? Module(string name) => Modules.FirstOrDefault(x => x.Name == name);

    /// <summary>The functions that a default, a computed column, an index or a view calls, each with its module (072, 101, 099).</summary>
    public IReadOnlyCollection<(string Module, string Name)> CalledFunctions =>
        Modules
            .SelectMany(module =>
                module
                    .Entities.SelectMany(x =>
                        x.Model.Properties.Select(y => y.Default?.Call)
                            .Concat(x.Model.Properties.SelectMany(y => y.Kept?.Calls ?? []))
                            .Concat(
                                x.Model.Indexes.SelectMany(y => y.Members).SelectMany(y => y.Calls)
                            )
                    )
                    .Where(x => x is { IsOfTheDatabase: true })
                    .Select(x => (x!.Library ?? module.Name, x.Name))
            )
            .Concat(Views.SelectMany(x => x.Calls).Select(x => (x.Module, x.Function)))
            .ToHashSet();

    /// <summary>The modules whose session values an entity of another module reads (123).</summary>
    public IReadOnlyCollection<string> ModulesReadByOthers =>
        Modules
            .SelectMany(x => x.Entities.SelectMany(y => SessionReads.Of(y.Model)))
            .Select(x => x.Module)
            .OfType<string>()
            .ToHashSet();

    /// <summary>The entity of a name as it is written in <paramref name="module"/>.</summary>
    public EntityShape? Entity(string module, string written)
    {
        var name = QualifiedEntityName.Meant(module, written);

        return Module(name.Module)?.Entities.FirstOrDefault(x => x.Name == name.Entity);
    }

    /// <summary>
    /// The same schema, where a call of the language (105) has its <c>std.</c> if the migrations still have a function of its name
    /// in the module: a replay would read the name alone as a call of that one.
    /// </summary>
    /// <param name="functionsOf">The functions that the migrations give a module.</param>
    public SchemaShape Beside(System.Func<string, IReadOnlyList<DatabaseFunction>> functionsOf) =>
        this with
        {
            Modules = [.. Modules.Select(x => x.Beside(functionsOf(x.Name)))],
        };

    /// <summary>The shape of models that passed the rules of a schema: those of a project, or a replayed schema.</summary>
    public static SchemaShape Of(
        IEnumerable<SchemaModel> modules,
        NamingConvention convention,
        TargetDatabase target = TargetDatabase.Every
    )
    {
        var models = modules.ToList();
        var linked = SchemaLinker.Link([.. models], convention, target);

        var shapes = ModuleFunctions
            .Called(linked)
            .Select(x => ModuleShape.Of(x, convention, target))
            .ToList();

        return new SchemaShape(shapes, models)
        {
            // One that something else makes reads nothing that is known, and may be what the others read.
            Views =
            [
                .. shapes.SelectMany(x => x.ExternalViews).Select(ViewShape.OfExternal),
                .. ViewShape.InOrder(linked, convention, target),
            ],
        };
    }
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

    /// <summary>The views that something else makes (099), whose members it declares; none is among its entities.</summary>
    public IReadOnlyList<EntityShape> ExternalViews { get; init; } = [];

    /// <summary>Its session values (041).</summary>
    public IReadOnlyList<SessionValueModel> Sessions { get; init; } = [];

    /// <summary>Those that its entities may read (123): its own, and those of the other modules, which name theirs.</summary>
    public IReadOnlyList<SessionValueModel> SeenSessions { get; init; } = [];

    /// <summary>Its functions of the database (066).</summary>
    public IReadOnlyList<DatabaseFunction> Functions { get; init; } = [];

    /// <summary>What <see cref="SchemaShape.Beside"/> says, of this module.</summary>
    /// <param name="replayed">The functions that the migrations give it.</param>
    public ModuleShape Beside(IReadOnlyList<DatabaseFunction> replayed)
    {
        var names = Functions.Concat(replayed).Select(x => x.Name).ToHashSet();

        if (!names.Any(x => LanguageFunctions.Find(x) is not null))
        {
            return this;
        }

        var calls = new LanguageCalls(names.Contains);

        return this with
        {
            Entities = [.. Entities.Select(x => x.With(calls))],
        };
    }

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

        var shapes = module
            .Tables.Select(x =>
                EntityShapes.Of(
                    x,
                    module.ModuleName,
                    schema,
                    targets,
                    convention,
                    module.SeenSessions,
                    DeclaredFunctions.Of(module),
                    target
                )
            )
            .ToLookup(x => x.Model.IsView);

        return new ModuleShape(module.ModuleName, schema, module.ModuleSchema, [.. shapes[false]])
        {
            Sessions = module.Sessions,
            SeenSessions = module.SeenSessions,
            HasViews = module.Views.Count > 0 || shapes[true].Any(),
            ExternalViews = [.. shapes[true]],
            Functions = module.ModuleFunctions,
        };
    }
}
