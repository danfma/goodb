using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Planning.Blocking;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// Writes the migration that takes what the migrations give to the schema of the project, in an order that replays
/// (specs/031, "What <c>create</c> writes" and "Order").
/// </summary>
internal sealed class MigrationPlanner
{
    private readonly ReplayedSchema _replayed;
    private readonly SchemaShape _project;
    private readonly NamingConvention _convention;
    private readonly ExtensionLines _extensions;
    private readonly SchemaMatch _match;
    private readonly Blockage _blockage;
    private readonly KeyRedefinitions _keys;
    private readonly MigrationText _migration = new();
    private readonly DeclareBlock _declare = new();
    private readonly HashSet<EntityPair> _declared = [];
    private readonly List<(EntityPair Pair, BlockChanges Changes)> _changed = [];

    private MigrationPlanner(
        ReplayedSchema replayed,
        SchemaShape project,
        NamingConvention convention,
        ExtensionLines extensions
    )
    {
        _convention = convention;
        _extensions = extensions;
        _replayed = replayed;
        _project = project;
        (_match, _blockage) = BlockedEntities.Of(replayed, project);
        _keys = KeyRedefinitions.Of(Writable, project);
    }

    private IEnumerable<EntityPair> Writable =>
        _match.Pairs.Where(x =>
            !_blockage.Holds(x.QualifiedName) && !ExternalEntityStatements.Concerns(x)
        );

    private IEnumerable<EntityShape> Created =>
        _match.NewEntities.Where(x => !_blockage.Holds(x.QualifiedName) && !x.Model.IsExternal);

    public static MigrationPlan Plan(
        SchemaState state,
        SchemaShape project,
        NamingConvention convention,
        IReadOnlyList<DatabaseExtension> extensions
    )
    {
        var planner = new MigrationPlanner(
            new ReplayedSchema(state, convention),
            project,
            convention,
            new ExtensionLines(state.Extensions, extensions)
        );

        planner.WriteAll();

        return new MigrationPlan(
            planner._migration.ToString(),
            planner.Unwritten(),
            planner._blockage.UnmovedModules
        );
    }

    private HashSet<QualifiedEntityName> Unwritten() =>
        [
            .. _blockage.Entities.Keys,
            .. _match.GoneEntities.Except(Leaving()).Select(x => x.QualifiedName),
        ];

    private void WriteAll()
    {
        // Before the modules and the tables, which may need what an extension brings.
        foreach (var line in _extensions.Declared)
        {
            _migration.Add(line);
        }

        WriteModules();
        WriteExternals();

        // A kept entity that comes back under another table frees the one it had, for one that moves or is created.
        foreach (var pair in Writable.Where(x => x.IsRestored))
        {
            Restore(pair);
        }

        foreach (var pair in TableRenameOrder.Of(Writable.Where(x => !_declared.Contains(x))))
        {
            Retable(pair);
        }

        var created = Created.ToList();
        var waiting = _keys.WaitingAmong(created);

        foreach (var entity in created.Where(x => !waiting.Contains(x.QualifiedName)))
        {
            Create(entity);
        }

        foreach (var pair in Writable)
        {
            _changed.Add(
                (pair, EntityChanges.Of(pair, _keys.DeclaredIn(pair), _project, _convention))
            );
        }

        var needed = NeededByDeclare(created, waiting);
        WriteDeclare([.. created.Where(x => needed.Contains(x.QualifiedName))]);

        foreach (
            var entity in created.Where(x =>
                waiting.Contains(x.QualifiedName) && !needed.Contains(x.QualifiedName)
            )
        )
        {
            Create(entity);
        }

        WriteBlocks();
        WriteBlocked();
        WriteCompletions();
        WriteKept();
    }

    private void WriteModules()
    {
        foreach (var module in _project.Modules.Where(x => x.Entities.Count > 0))
        {
            if (_replayed.Live.Module(module.Name) is null)
            {
                Introduce(module);
            }
        }

        WriteSessions();
        WriteFunctions();

        var moving = ModuleMoveOrder.Of(_project, _match, _replayed, _blockage.UnmovedModules);

        foreach (var module in moving)
        {
            _migration.Add(new ChangeLine(Moving(module)));
        }
    }

    // Before the entities, whose policies and defaults read them.
    private void WriteSessions()
    {
        foreach (var module in _project.Modules.Where(x => x.Entities.Count > 0))
        {
            var lines = new SessionLines(
                module.Name,
                _replayed.SessionsOf(module.Name),
                x => _replayed.Reads(module.Name, x)
            );

            foreach (var line in lines.To(module.Sessions))
            {
                _migration.Add(module.Name, line);
            }
        }
    }

    // Before the entities, whose defaults call them.
    private void WriteFunctions()
    {
        foreach (var module in _project.Modules.Where(x => x.Entities.Count > 0))
        {
            var lines = new FunctionLines(
                _replayed.FunctionsOf(module.Name),
                x => _replayed.Calls(module.Name, x)
            );

            var called = module
                .Entities.SelectMany(x => x.Model.Properties)
                .Select(x => x.Default?.Function)
                .OfType<string>()
                .ToHashSet();

            foreach (var line in lines.To(module.Functions, called))
            {
                _migration.Add(module.Name, line);
            }
        }
    }

    // Before what may refer to them.
    private void WriteExternals()
    {
        foreach (var (verb, entity) in ExternalEntityStatements.Of(_match, _blockage))
        {
            _migration.AddBlock(entity.Module, Head(entity, entity.Name, verb), Members(entity));
        }
    }

    private void Introduce(ModuleShape module)
    {
        if (!_replayed.IsKeptModule(module.Name))
        {
            var schema = DeclarationText.Schema(module.Annotated);
            var annotated = schema is null ? string.Empty : " " + schema;

            _migration.CreateModule(
                module.Name,
                new ChangeLine($"create module {module.Name}{annotated};")
            );

            return;
        }

        _migration.Add(
            new ChangeLine(
                $"restore module {module.Name};",
                ["The database schema that was kept comes back."]
            )
        );
    }

    private static string Moving(ModuleShape module) =>
        DeclarationText.Schema(module.Annotated) is { } schema
            ? $"alter module {module.Name} {schema};"
            : $"alter module {module.Name} {{ remove @schema; }}";

    // The name of the table is a statement of its own, before anything that derives a name from it.
    private void Retable(EntityPair pair) =>
        _migration.Add(pair.Module, Retabling(pair, pair.Name));

    private static ChangeLine Retabling(EntityPair pair, string name) =>
        DeclarationText.Table(pair.Target.Model) is { } table
            ? new ChangeLine($"alter {table} entity {name};")
            : new ChangeLine($"alter entity {name} {{ remove @table; }}");

    // The new entities that a reference of the 'declare' points to, and those that they need, of the ones that wait for
    // it: their tables have to be there when its foreign keys are made, which is before the 'run'.
    private HashSet<QualifiedEntityName> NeededByDeclare(
        IReadOnlyList<EntityShape> created,
        IReadOnlySet<QualifiedEntityName> waiting
    )
    {
        var needed = new HashSet<QualifiedEntityName>();

        var reached = new Stack<QualifiedEntityName>(
            Writable.SelectMany(pair =>
            {
                var declared = _keys.DeclaredIn(pair);

                return Referred(pair.Target, declared.Has);
            })
        );

        while (reached.TryPop(out var name))
        {
            if (waiting.Contains(name) && needed.Add(name))
            {
                var entity = created.First(x => x.QualifiedName == name);

                foreach (var next in Referred(entity, _ => true))
                {
                    reached.Push(next);
                }
            }
        }

        return needed;
    }

    private static IEnumerable<QualifiedEntityName> Referred(
        EntityShape entity,
        Func<string, bool> isAskedAbout
    ) =>
        entity
            .Members.Where(x => x.IsReference && isAskedAbout(x.Name))
            .Select(x => QualifiedEntityName.Meant(entity.Module, x.Type));

    private void Create(EntityShape entity) =>
        _migration.AddBlock(entity.Module, Head(entity, entity.Name), Members(entity));

    private static string Head(EntityShape entity, string name, string verb = "create")
    {
        var model = entity.Model;

        var annotations = model
            .Constraints.Where(x => !IsWrittenOnMember(model, x))
            .Select(DeclarationText.OfEntity)
            .Concat(model.Policies.Select(DeclarationText.OfPolicy))
            .Prepend(DeclarationText.Table(model))
            .Where(x => x is not null)
            .Distinct();

        return string.Join(" ", annotations.Prepend(verb).Append($"entity {name}"));
    }

    private static List<ChangeLine> Members(EntityShape entity) =>
        [
            .. entity.Members.Select(x =>
                ChangeLine.Writing(null, DeclarationText.Member(entity.Model, x.Name))
            ),
        ];

    private static bool IsWrittenOnMember(EntityModel model, ConstraintModel constraint) =>
        constraint.Kind is ConstraintKind.Primary or ConstraintKind.Unique
        && constraint.Targets.Count == 1
        && model.Properties.Any(x => x.Name == constraint.Targets[0]);

    private void Restore(EntityPair pair)
    {
        var references = pair
            .Target.Members.Where(x =>
                x.IsReference && pair.Kept!.References.Any(y => y.Member == x.Name)
            )
            .ToList();

        var comments = references
            .SelectMany(x =>
                KeptPartNames
                    .WarningOf(pair.Kept!.References.First(y => y.Member == x.Name))
                    .Concat(
                        OrphanQuery.WarningOf(
                            pair.Target,
                            x,
                            _project.Entity(pair.Module, x.Type)!,
                            _convention
                        )
                    )
            )
            .Prepend("The entity comes back with its rows, which may be out of date.")
            .ToList();

        var line = new ChangeLine($"restore entity {pair.Name};", comments);

        // A target whose key this migration changes has the other one until its 'declare'.
        if (_keys.IsReferredBy(pair.Target) || references.Any(x => !HasKeyFor(pair, x)))
        {
            _declare.Add(
                pair.QualifiedName,
                name => line with { Code = $"restore entity {name};" }
            );

            _declared.Add(pair);

            if (!pair.Source.HasTableOf(pair.Target))
            {
                _declare.Add(pair.QualifiedName, name => Retabling(pair, name));
            }
        }
        else
        {
            _migration.Add(pair.Module, line);
        }
    }

    // A kept column takes the type of the key it comes back to by the rules of 'alter'.
    private bool HasKeyFor(EntityPair pair, MemberShape reference)
    {
        var kept = pair.Kept!.References.First(x => x.Member == reference.Name);
        var target = _project.Entity(pair.Module, reference.Type)!;

        return ColumnAlteration.Allows(
            kept,
            reference,
            pair.Target,
            target.SingleKeyType,
            target.SingleKeyColumnType
        );
    }

    private void WriteDeclare(IReadOnlyList<EntityShape> created)
    {
        // What lets go of a key comes first.
        foreach (var (pair, changes) in _changed.Where(x => x.Changes.Unlinked.Count > 0))
        {
            _declare.Alter(pair.QualifiedName, changes.Unlinked);
        }

        foreach (var entity in Kept().Where(IsReferrerOfRedefined))
        {
            _declare.Add(
                entity.QualifiedName,
                name => new ChangeLine($"keep entity {name};", Aside: $"drop entity {name};")
            );
        }

        foreach (var entity in created)
        {
            _declare.Create(entity.QualifiedName, name => Head(entity, name), Members(entity));
        }

        foreach (var (pair, changes) in _changed.Where(x => x.Changes.Declared.Count > 0))
        {
            _declare.Alter(pair.QualifiedName, changes.Declared);
        }

        _declare.WriteTo(_migration);
    }

    // An external entity is forgotten, and never kept: there is no table of the project to hold on to.
    private IReadOnlyList<EntityShape> Kept() => [.. Leaving().Where(x => !x.Model.IsExternal)];

    private IReadOnlyList<EntityShape> Leaving() => KeepOrder.Of(_match, _blockage);

    private bool IsReferrerOfRedefined(EntityShape entity) => _keys.IsReferredBy(entity);

    private void WriteBlocks()
    {
        foreach (var (pair, changes) in _changed.Where(x => x.Changes.Written.Count > 0))
        {
            _migration.AddBlock(pair.Module, $"alter entity {pair.Name}", changes.Written);
        }
    }

    private void WriteBlocked()
    {
        foreach (var (module, comments) in _blockage.Modules)
        {
            _migration.Add(module, new ChangeLine("todo;", comments));
        }

        foreach (var (entity, comments) in _blockage.Entities)
        {
            _migration.Add(entity.Module, new ChangeLine("todo;", comments));
        }
    }

    private void WriteCompletions()
    {
        var completed = _changed.Where(x => x.Changes.Completions.Count > 0).ToList();

        if (completed.Any(x => x.Changes.NeedsFill))
        {
            _migration.Add(
                new ChangeLine(
                    "todo;",
                    [
                        "Give each row that exists its own value before the members below are required.",
                    ]
                )
            );
        }

        foreach (var (pair, changes) in completed)
        {
            _migration.AddBlock(pair.Module, $"alter entity {pair.Name}", changes.Completions);
        }
    }

    private void WriteKept()
    {
        foreach (var line in _extensions.Kept)
        {
            _migration.Add(line);
        }

        var leaving = Leaving();

        foreach (var entity in leaving.Where(x => x.Model.IsExternal || !IsReferrerOfRedefined(x)))
        {
            _migration.Add(
                entity.Module,
                entity.Model.IsExternal ? Forgetting(entity) : Keeping(entity)
            );
        }

        foreach (var module in _replayed.Live.Modules.Where(x => _project.Module(x.Name) is null))
        {
            if (module.Entities.All(leaving.Contains))
            {
                _migration.Add(
                    new ChangeLine(
                        $"keep module {module.Name};",
                        Aside: $"drop module {module.Name};"
                    )
                );
            }
        }
    }

    private static ChangeLine Forgetting(EntityShape entity) => new($"drop entity {entity.Name};");

    private static ChangeLine Keeping(EntityShape entity)
    {
        var comments = entity.Members.Any(x => x.IsReference)
            ? new[] { "Its foreign keys go; the table and its data stay." }
            : null;

        return new ChangeLine(
            $"keep entity {entity.Name};",
            comments,
            $"drop entity {entity.Name};"
        );
    }
}
