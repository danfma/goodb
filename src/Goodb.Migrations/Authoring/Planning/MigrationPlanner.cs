using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Planning.Blocking;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Views;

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
    private readonly IReadOnlyList<EntityShape> _leaving;
    private readonly KeyRedefinitions _keys;
    private readonly ExternalKeyChanges _externals;
    private readonly EarlyDepartures _departures;
    private readonly MigrationText _migration;
    private readonly DeclareBlock _declare = new();
    private readonly HashSet<EntityPair> _declared = [];
    private readonly List<(EntityPair Pair, BlockChanges Changes)> _changed = [];
    private readonly List<MovedFunction> _moved = [];
    private readonly IReadOnlyList<string> _retyped;
    private readonly ViewLines _views;
    private readonly ViewSuccession _succession;
    private readonly IReadOnlyList<WaitingKeys> _waiting;
    private readonly UnfollowedMembers _unfollowed;

    private MigrationPlanner(
        ReplayedSchema replayed,
        SchemaShape project,
        NamingConvention convention,
        ExtensionLines extensions,
        IReadOnlyList<string> retyped,
        PlanOrder order,
        WrittenStatements opening,
        IReadOnlyList<WaitingKeys> waiting,
        UnfollowedMembers unfollowed
    )
    {
        _unfollowed = unfollowed;
        _migration = new MigrationText(opening);
        _waiting = waiting;
        _retyped = retyped;
        _convention = convention;
        _extensions = extensions;
        _replayed = replayed;
        _project = project;
        (_match, _blockage) = BlockedEntities.Of(replayed, project, order);

        _views = new ViewLines(
            replayed.Live.Views,
            project.Views,
            [.. project.Entities],
            _match.UnderViews
        );

        _leaving = KeepOrder.Of(_match, _blockage);
        _succession = new ViewSuccession(_views, _match, _blockage, _leaving, project);
        _keys = KeyRedefinitions.Of(Writable, project, unfollowed);

        _externals = ExternalKeyChanges.Of(
            ExternalEntityStatements.Of(_match, _blockage),
            _match,
            Writable,
            _keys
        );

        _departures = EarlyDepartures.Of(
            DeclaredExternals,
            _match,
            _leaving,
            [.. Writable],
            convention
        );
    }

    private IEnumerable<EntityPair> Writable => _blockage.WritableOf(_match);

    private IReadOnlyList<EntityShape> DeclaredExternals =>
        [.. _externals.BeforeReferrers.Concat(_externals.BeforeDeclare).Select(x => x.Entity)];

    private IEnumerable<EntityShape> Created =>
        _match.NewEntities.Where(x => !_blockage.Holds(x.QualifiedName) && !x.Model.IsExternal);

    // Those that neither a change of a key nor a view of their name takes away.
    private IEnumerable<EntityShape> LeavingLast =>
        _leaving.Where(x =>
            !_departures.Has(x)
            && !_views.TakesTheNameOf(x)
            && (x.Model.IsExternal || !IsReferrerOfRedefined(x))
        );

    /// <param name="state">What the migrations give, with the opening.</param>
    /// <param name="project">The schema of the project.</param>
    /// <param name="convention">The naming convention of the project.</param>
    /// <param name="extensions">The extensions that the project declares.</param>
    /// <param name="target">The databases that the project says its schema runs on (077).</param>
    /// <param name="retyped">The columns that the SQL of a <c>declare</c> gives another type.</param>
    /// <param name="order">What waits for a later migration.</param>
    /// <param name="opening">What the migration starts with; nothing where it is null.</param>
    /// <param name="unfollowed">The references that do not follow the key of an external entity; none where it is null.</param>
    public static MigrationPlan Plan(
        SchemaState state,
        SchemaShape project,
        NamingConvention convention,
        IReadOnlyList<DatabaseExtension> extensions,
        TargetDatabase target = TargetDatabase.Every,
        IReadOnlyList<string>? retyped = null,
        PlanOrder order = default,
        WrittenStatements? opening = null,
        UnfollowedMembers? unfollowed = null
    )
    {
        var replayed = new ReplayedSchema(state, convention, target);
        var schema = SchemaBeforeKeys.Of(replayed, state, project, order, convention, target);

        var planner = new MigrationPlanner(
            replayed,
            schema.Project.Beside(replayed.FunctionsOf),
            convention,
            new ExtensionLines(state.Extensions, extensions),
            retyped ?? [],
            order,
            opening ?? WrittenStatements.None,
            schema.Waiting,
            unfollowed ?? UnfollowedMembers.None
        );

        planner.WriteAll();

        return new MigrationPlan(
            planner._migration.Written(),
            planner.Unwritten(),
            planner._blockage.UnmovedModules
        )
        {
            Refused =
            [
                .. planner._changed.SelectMany(x => x.Changes.Refused),
                .. planner.ViewsThatWouldCall(),
            ],
            MovedFunctions = planner._moved,
            HasDeclare = !planner._declare.IsEmpty,
            DeclaresExternals = planner.DeclaredExternals.Count > 0,
            LeftReadersToATable = planner._match.LeftReadersToATable,
            HasKeysThatWait = schema.Waiting.Count > 0,
        };
    }

    private HashSet<QualifiedEntityName> Unwritten() =>
        [
            .. _blockage.Entities.Keys,
            .. _waiting.SelectMany(x => x.Unwritten),
            .. _match.GoneEntities.Except(_leaving).Select(x => x.QualifiedName),
        ];

    private void WriteAll()
    {
        // Before the modules and the tables, which may need what an extension brings.
        foreach (var line in _extensions.Declared)
        {
            _migration.Add(line);
        }

        // Before an entity that takes the name of one, and before a module goes that has some.
        foreach (var view in _views.Dropped)
        {
            _migration.Add(view.Module, new ChangeLine($"drop view {view.Name}"));
        }

        WriteModules();
        PlanChanges();
        WriteAheadOfExternals();

        foreach (var external in _externals.BeforeReferrers)
        {
            WriteExternal(external);
            WriteAdopted(external);
        }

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
        var waiting = _keys.WaitingAmong(created, _externals);

        foreach (var entity in created.Where(x => !waiting.Contains(x.QualifiedName)))
        {
            Create(entity);
        }

        foreach (var external in _externals.BeforeDeclare)
        {
            WriteExternal(external);
        }

        var needed = NeededByDeclare(created, waiting);
        WriteDeclare([.. created.Where(x => needed.Contains(x.QualifiedName))]);

        foreach (var external in _externals.BeforeDeclare)
        {
            WriteAdopted(external);
        }

        foreach (
            var entity in created.Where(x =>
                waiting.Contains(x.QualifiedName) && !needed.Contains(x.QualifiedName)
            )
        )
        {
            Create(entity);
        }

        WriteBlocks();
        WriteUndecided();
        WriteBlocked();
        WriteCompletions();
        WriteViews();
        WriteKept();
    }

    private void PlanChanges()
    {
        var pairs = Writable.Select(x => (Pair: x, Declared: _keys.DeclaredIn(x))).ToList();

        var externals = DeclaredExternals;

        var declared = pairs
            .Where(x => x.Declared.Members.Count > 0)
            .Select(x => x.Pair.Target)
            .ToList();

        foreach (var (pair, members) in pairs)
        {
            var before = declared.TakeWhile(x => x.QualifiedName != pair.QualifiedName).ToList();

            var places = new RemovalPlaces(
                pair,
                externals,
                before,
                declared,
                _departures,
                _convention
            );

            _changed.Add(
                (pair, EntityChanges.Of(pair, members, places, _project, _replayed, _convention))
            );
        }
    }

    // What is removed by a name that the declaration of an external entity would change, and what leaves with columns that
    // it would take for others.
    private void WriteAheadOfExternals()
    {
        foreach (var (pair, changes) in _changed.Where(x => x.Changes.AheadOfExternals.Count > 0))
        {
            _migration.AddBlock(pair.Module, $"alter entity {pair.Name}", changes.AheadOfExternals);
        }

        foreach (var entity in _leaving.Where(x => _departures.Has(x) && !_views.TakesTheNameOf(x)))
        {
            Leave(entity);
        }
    }

    // After all that they may read. What waits for a decision is written as a 'todo'.
    private void WriteViews()
    {
        foreach (var step in _succession.Steps)
        {
            switch (step.Kind)
            {
                case SuccessionKind.Leaving when LeavingLast.Contains(step.Entity!):
                    Leave(step.Entity!);
                    break;
                case SuccessionKind.Written:
                    _migration.AddVerbatim(step.Module, step.Lines);
                    break;
                case SuccessionKind.Waiting:
                    _migration.Add(
                        step.Module,
                        new ChangeLine(
                            "todo",
                            ["Once what is left above is decided, write:", .. step.Lines]
                        )
                    );

                    break;
                case SuccessionKind.OverTable:
                    _migration.Add(step.Module, OverATable(step));
                    break;
            }
        }
    }

    // A replay may read such a view with the function until that is dropped, so that no file says what the schema says.
    private IEnumerable<DiagnosticInfo> ViewsThatWouldCall() =>
        _views
            .Declared.Select(x => x.View)
            .SelectMany(view =>
                WordsOfFormerFunctions(view)
                    .Select(x =>
                        ViewRules.Problem(
                            view.Model.NameLocation,
                            $"View '{view.Name}' has '{x.Written}', which the migrations may read as a call of 'function {x.Function}', since they still have it and the schema no longer does: write it in the schema {x.Instead}, and run 'goodb migration create' again"
                        )
                    )
            );

    private IEnumerable<(string Function, string Written, string Instead)> WordsOfFormerFunctions(
        ViewShape view
    )
    {
        if (
            view.HasDistinctBeforeParenthesis && IsFormerFunction(view, UnitParser.DistinctFunction)
        )
        {
            yield return (
                UnitParser.DistinctFunction,
                "select distinct (…)",
                "with a name that the value has before it, as 'let value = (…) select distinct value', or, where the parentheses hold all of it and it begins with a name, without them, as 'select distinct x'"
            );
        }

        foreach (var name in view.LanguageNamesAlone.Where(x => IsFormerFunction(view, x)))
        {
            yield return (name, $"{name}(…)", $"as '{LanguageFunctions.Library}.{name}(…)'");
        }
    }

    // The schema has the function no more, and the migrations still have it.
    private bool IsFormerFunction(ViewShape view, string name) =>
        _replayed.FunctionsOf(view.Module).Any(x => x.Name == name)
        && _project.Module(view.Module)?.Functions.Any(x => x.Name == name) is not true;

    private void WriteModules()
    {
        var called = _project.CalledFunctions;
        var readByOthers = _project.ModulesReadByOthers;

        var restored = ModulesToRestore();

        // A module that declares nothing but functions that others call has its statements too (072), and so has one whose
        // session values others read (123).
        var written = _project
            .Modules.Where(x =>
                x.Entities.Count > 0
                || x.HasViews
                || restored.Contains(x.Name)
                || called.Any(y => y.Module == x.Name)
                || readByOthers.Contains(x.Name)
            )
            .ToList();

        foreach (var module in written)
        {
            if (_replayed.Live.Module(module.Name) is null)
            {
                Introduce(module);
            }
        }

        // One that the schema declares no more comes back for the columns that call it (072).
        foreach (var name in restored.Where(x => _project.Module(x) is null))
        {
            _migration.Add(Restoring(name));
        }

        WriteSessions(readByOthers);
        WriteFunctions(called, [.. _project.Modules.Where(x => written.Contains(x) || IsLive(x))]);

        var moving = ModuleMoveOrder.Of(_project, _match, _replayed, _blockage.UnmovedModules);

        foreach (var module in moving)
        {
            _migration.Add(new ChangeLine(Moving(module)));
        }
    }

    // A restored entity brings back defaults, and what they call has to be live (072).
    private IReadOnlyList<string> ModulesToRestore() =>
        [
            .. Writable
                .Where(x => x.IsRestored)
                .SelectMany(x => _replayed.ModulesCalledBy(x.Kept!))
                .Where(_replayed.IsKeptModule)
                .Distinct(),
        ];

    // Before the entities, whose policies and defaults read them.
    private void WriteSessions(IReadOnlyCollection<string> readByOthers)
    {
        // One that the migrations gave values is kept as the schema says, though nothing reads them any more.
        var written = _project.Modules.Where(x =>
            x.Entities.Count > 0
            || readByOthers.Contains(x.Name)
            || (IsLive(x) && _replayed.SessionsOf(x.Name).Count > 0)
        );

        foreach (var module in written)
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

    // A kept module that the plan does not restore takes no statement.
    private bool IsLive(ModuleShape module) => _replayed.Live.Module(module.Name) is not null;

    // Before the entities and the views of every module, which call them.
    private void WriteFunctions(
        IReadOnlyCollection<(string Module, string Name)> called,
        IReadOnlyList<ModuleShape> modules
    )
    {
        foreach (var module in modules)
        {
            var moved = MovedFrom(module);
            _moved.AddRange(moved);

            var lines = new FunctionLines(
                [
                    .. _replayed
                        .FunctionsOf(module.Name)
                        .Where(x => moved.All(y => y.Name != x.Name)),
                ],
                x => _replayed.CallerOf(module.Name, x),
                x => IsCalledByWaitingView(module.Name, x)
            );

            var calledHere = called
                .Where(x => x.Module == module.Name)
                .Select(x => x.Name)
                .ToHashSet();

            foreach (var line in lines.To(module.Functions, calledHere))
            {
                _migration.Add(module.Name, line);
            }
        }
    }

    private bool IsCalledByWaitingView(string module, string function) =>
        _replayed
            .CallersOf(module)
            .Any(x =>
                x.Place == CallPlace.View && x.Function == function && _succession.Waits(x.Entity)
            );

    // Those of the module that the schema declares in another one, as the same functions of the database.
    private IReadOnlyList<MovedFunction> MovedFrom(ModuleShape module)
    {
        var elsewhere = _project
            .Modules.Where(x => x.Name != module.Name)
            .SelectMany(x => x.Functions)
            .Select(FunctionText.InDatabase)
            .ToHashSet();

        return
        [
            .. _replayed
                .FunctionsOf(module.Name)
                .Where(x =>
                    module.Functions.All(y => y.Name != x.Name)
                    && elsewhere.Contains(FunctionText.InDatabase(x))
                )
                .Select(x => new MovedFunction(
                    module.Name,
                    x.Name,
                    WasCalledByMember(module.Name, x.Name)
                )),
        ];
    }

    // By a member of a live entity, or of one that the migration brings back.
    private bool WasCalledByMember(string module, string function) =>
        _replayed.IsCalledByLiveMember(module, function)
        || Writable
            .Where(x => x.IsRestored)
            .Any(x => _replayed.IsCalledByMember(x.Kept!, module, function));

    private void WriteExternal(DeclaredWhole external) =>
        _migration.AddBlock(
            external.Entity.Module,
            Head(external.Entity, external.Entity.Name, external.Verb),
            Body(external.Entity, external.Verb, external.Indexes)
        );

    // What its table has not, and takes from the project once it is adopted.
    private void WriteAdopted(DeclaredWhole external)
    {
        var entity = external.Entity;

        if (external.IndexesAfter.Count > 0)
        {
            _migration.AddBlock(
                entity.Module,
                $"alter entity {entity.Name}",
                AdoptedIndexes.LinesOf(external.IndexesAfter)
            );
        }

        if (external.ComputedAfter.Count > 0)
        {
            _migration.AddBlock(
                entity.Module,
                $"alter entity {entity.Name}",
                external.ComputedAfter
            );
        }

        // 'adopt' says what a table has and makes nothing, and the table of another owner has no policy of Goodb.
        if (entity.Model.Policies.Count > 0)
        {
            _migration.AddBlock(
                entity.Module,
                $"alter entity {entity.Name}",
                AdoptedPolicies.LinesOf(entity.Model, _replayed.Target)
            );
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
                new ChangeLine($"create module {module.Name}{annotated}")
            );

            return;
        }

        _migration.Add(Restoring(module.Name));
    }

    private static string Moving(ModuleShape module) =>
        DeclarationText.Schema(module.Annotated) is { } schema
            ? $"alter module {module.Name} {schema}"
            : $"alter module {module.Name} {{ remove @schema }}";

    // The name of the table is a statement of its own, before anything that derives a name from it.
    private void Retable(EntityPair pair) =>
        _migration.Add(pair.Module, Retabling(pair, pair.Name));

    private static ChangeLine Retabling(EntityPair pair, string name) =>
        new(DeclarationText.Retabling(pair.Target.Model, name));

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

                return pair.Target.TargetsOf(declared.Has);
            })
        );

        while (reached.TryPop(out var name))
        {
            if (waiting.Contains(name) && needed.Add(name))
            {
                var entity = created.First(x => x.QualifiedName == name);

                foreach (var next in entity.TargetsOf(_ => true))
                {
                    reached.Push(next);
                }
            }
        }

        return needed;
    }

    private void Create(EntityShape entity) =>
        _migration.AddBlock(entity.Module, Head(entity, entity.Name), Body(entity));

    private static string Head(EntityShape entity, string name, string verb = "create")
    {
        var table = DeclarationText.Table(entity.Model);

        return table is null ? $"{verb} entity {name}" : $"{verb} {table} entity {name}";
    }

    private static List<IWrittenLines> Body(
        EntityShape entity,
        string verb = "create",
        IReadOnlyList<IndexModel>? indexes = null
    )
    {
        var model = entity.Model;
        var statedIndexes = indexes ?? model.Indexes;

        var lines = new List<IWrittenLines>(
            entity.Members.Select(x =>
                ChangeLine.Writing(
                    null,
                    DeclarationText.Member(
                        model,
                        x.Name,
                        memberIndexes: statedIndexes,
                        includeEntityChecks: true
                    )
                )
            )
        );

        lines.AddRange(
            model.Collections.Select(x => ChangeLine.Writing(null, DeclarationText.Collection(x)))
        );

        var rules = model
            .Constraints.Where(x => !DeclarationText.IsWrittenOnMember(model, x))
            .Select(DeclarationText.OfEntity)
            .Concat(
                statedIndexes
                    .Where(x => !DeclarationText.IsIndexWrittenOnMember(model, x))
                    .Select(DeclarationText.OfIndex)
            )
            .Concat(
                verb == ExternalEntityStatements.Adopt
                    ? []
                    : model.Policies.Select(DeclarationText.OfPolicy)
            )
            .Distinct()
            .Select(x => (IWrittenLines)new ChangeLine(x))
            .ToList();

        if (rules.Count > 0)
        {
            lines.Add(new IndentedBlock("rules {", rules));
        }

        return lines;
    }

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

        var line = new ChangeLine($"restore entity {pair.Name}", comments);

        var removals = RemovalsOfPartsThatLeft(pair);

        // A target whose key this migration changes has the other one until its 'declare', or until right before it.
        if (
            _keys.IsReferredBy(pair.Target)
            || _externals.AreReferredBy(pair.Target)
            || removals.Count > 0
            || references.Any(x => !HasKeyFor(pair, x))
        )
        {
            _declare.Add(pair.QualifiedName, name => line with { Code = $"restore entity {name}" });

            if (removals.Count > 0)
            {
                _declare.Alter(pair.QualifiedName, removals);
            }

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

    // What a kept entity comes back with, over a part that the key of a reference has no more.
    private List<ChangeLine> RemovalsOfPartsThatLeft(EntityPair pair)
    {
        // A 'unique' without a name goes after its twins, when it is the one that is left.
        return pair
            .ConstraintsOfPartsThatLeft.OrderBy(x => x.Constraint.SqlName is null)
            .Select(x =>
                ConstraintChanges.RemovalOf(
                    x.Constraint,
                    pair.Source.Model.NameOf(
                        x.Constraint,
                        x.Owner,
                        pair.Source.Targets,
                        _convention
                    )
                )
            )
            .Concat(
                pair.IndexesOfPartsThatLeft.Select(x =>
                        IndexDefinitions.NameOf(
                            pair.Source.Model,
                            x,
                            pair.Source.Table.Name,
                            pair.Source.Targets,
                            _convention
                        )
                            is { } name
                            ? DeclarationText.OfIndexNamed(x, name)
                            : null
                    )
                    .OfType<string>()
                    .Distinct()
            )
            .Select(x => new ChangeLine($"remove {x}"))
            .ToList();
    }

    // A kept column takes the type of the key it comes back to by the rules of 'alter'.
    private bool HasKeyFor(EntityPair pair, MemberShape reference)
    {
        var kept = pair.Kept!.References.First(x => x.Member == reference.Name);
        var target = _project.Entity(pair.Module, reference.Type)!;

        return ColumnAlteration.Allows(kept, reference, pair.Target, target);
    }

    private void WriteDeclare(IReadOnlyList<EntityShape> created)
    {
        // What reads a key as it was comes first.
        foreach (var (pair, changes) in _changed.Where(x => x.Changes.Ahead.Count > 0))
        {
            _declare.Alter(pair.QualifiedName, changes.Ahead);
        }

        DeclareLostKeysAndKept();

        foreach (var entity in created)
        {
            _declare.Create(entity.QualifiedName, name => Head(entity, name), Body(entity));
        }

        foreach (var (pair, changes) in _changed.Where(x => x.Changes.Declared.Count > 0))
        {
            _declare.Alter(pair.QualifiedName, changes.Declared);
        }

        _declare.WriteTo(_migration, _retyped, _replayed.Target);
    }

    private void DeclareLostKeysAndKept()
    {
        // A key that loses a reference goes after all that refers to its entity, and before what that reference is to.
        var losingKeys = _changed
            .Where(x => x.Changes.WithOwnKey.Count > 0)
            .ToDictionary(x => x.Pair.Source, x => x.Changes.WithOwnKey);

        foreach (
            var entity in KeepOrder.ReferrersFirst([
                .. Kept().Where(IsReferrerOfRedefined),
                .. losingKeys.Keys,
            ])
        )
        {
            if (losingKeys.TryGetValue(entity, out var changes))
            {
                _declare.Alter(entity.QualifiedName, changes);
            }
            else
            {
                _declare.Add(
                    entity.QualifiedName,
                    name => new ChangeLine($"keep entity {name}", Aside: $"drop entity {name}")
                );
            }
        }
    }

    // An external entity is forgotten, and never kept: there is no table of the project to hold on to.
    private IReadOnlyList<EntityShape> Kept() =>
        [.. _leaving.Where(x => !x.Model.IsExternal && !_departures.Has(x))];

    private bool IsReferrerOfRedefined(EntityShape entity) => _keys.IsReferredBy(entity);

    private void WriteBlocks()
    {
        foreach (var (pair, changes) in _changed.Where(x => x.Changes.Written.Count > 0))
        {
            _migration.AddBlock(pair.Module, $"alter entity {pair.Name}", changes.Written);
        }
    }

    private void WriteUndecided()
    {
        foreach (var (pair, changes) in _changed)
        {
            foreach (var comments in changes.Undecided)
            {
                _migration.Add(pair.Module, new ChangeLine("todo", comments));
            }
        }
    }

    private void WriteBlocked()
    {
        foreach (var (module, comments) in _blockage.Modules)
        {
            _migration.Add(module, new ChangeLine("todo", comments));
        }

        foreach (var keys in _waiting)
        {
            _migration.Add(keys.Externals[0].Module, new ChangeLine("todo", keys.Comments));
        }

        foreach (var (module, lines) in _unfollowed.LeftBy([.. Writable], _replayed.Target))
        {
            _migration.Add(
                module,
                new ChangeLine(
                    "todo",
                    [
                        "The key of an external entity has another type, and no statement gives it to what refers to it.",
                        "Write the SQL that gives each of these columns its new type, but those that are kept or dropped above:",
                        .. lines,
                    ]
                )
            );
        }

        var written = new HashSet<string>();

        foreach (var (entity, comments) in _blockage.Entities)
        {
            var said = comments.Where(x => !_blockage.IsOnce(x) || written.Add(x)).ToList();
            _migration.Add(entity.Module, new ChangeLine("todo", said));
        }
    }

    private void WriteCompletions()
    {
        var completed = _changed.Where(x => x.Changes.Completions.Count > 0).ToList();

        if (completed.Any(x => x.Changes.NeedsFill))
        {
            _migration.Add(
                new ChangeLine(
                    "todo",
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

        foreach (var entity in LeavingLast.Except(_succession.MakingWay))
        {
            Leave(entity);
        }

        // One that came back only for a restored default leaves again in the same migration (072).
        var leavingModules = _replayed
            .Live.Modules.Where(x => x.Entities.All(_leaving.Contains))
            .Select(x => x.Name)
            .Concat(ModulesToRestore())
            .Where(x => _project.Module(x) is null);

        foreach (var module in leavingModules)
        {
            _migration.Add(
                StayingCallerOf(module) is { } caller
                    ? KeepingLater(module, $"{caller.SaidFirst} that stays calls a function")
                : StayingReaderOf(module) is { } reader
                    ? KeepingLater(module, $"'{reader}' still reads a session value")
                : new ChangeLine($"keep module {module}", Aside: $"drop module {module}")
            );
        }
    }

    private void Leave(EntityShape entity) =>
        _migration.Add(
            entity.Module,
            entity.Model.IsExternal ? Forgetting(entity) : Keeping(entity)
        );

    // A column that stays keeps its default. A member that the schema still declares has it altered before, unless
    // nothing is written for its entity yet.
    private FunctionCaller? StayingCallerOf(string module) =>
        _replayed
            .CallersOf(module)
            .Concat(
                Writable
                    .Where(x => x.IsRestored)
                    .SelectMany(x => _replayed.CallersOf(module, x.Kept!))
            )
            .Where(caller =>
                caller.Entity.Module != module
                && (
                    _leaving.All(x => x.QualifiedName != caller.Entity)
                    || _succession.IsLeft(caller.Entity)
                )
                && Stays(caller)
            )
            .Select(x => (FunctionCaller?)x)
            .FirstOrDefault();

    // A view that the schema still declares is written before the modules leave, unless that waits for a decision.
    private bool Stays(FunctionCaller caller) =>
        caller.Place switch
        {
            CallPlace.View => _succession.Waits(caller.Entity),
            CallPlace.KeptColumn => true,
            _ => _blockage.Holds(caller.Entity) || !IsDeclared(caller),
        };

    private bool IsDeclared(FunctionCaller caller) =>
        _project.Entity(caller.Entity.Module, caller.Entity.Entity) is { } entity
        // An index (101) or a computed column (116) that the schema has no more goes with the changes of its entity.
        && (
            caller.Place is CallPlace.Index or CallPlace.Computed
            || entity.Members.Any(x => x.Name == caller.Member)
        );

    private static ChangeLine Restoring(string module) =>
        new($"restore module {module}", ["The database schema that was kept comes back."]);

    // A policy that waits for a person stays, with the member that it reads and the default of it. A default of a member that the
    // schema has is written anew (123).
    private QualifiedEntityName? StayingReaderOf(string module)
    {
        var readers = _replayed
            .Live.Modules.Where(x => x.Name != module)
            .SelectMany(x => x.Entities)
            .Where(x => !_leaving.Contains(x) || _succession.IsLeft(x.QualifiedName))
            .Concat(Writable.Where(x => x.IsRestored).Select(x => x.Source))
            .Where(x => IsReadByWhatStays(module, x));

        return readers.FirstOrDefault()?.QualifiedName;
    }

    private bool IsReadByWhatStays(string module, EntityShape source)
    {
        if (SessionReads.Of(source.Model).All(x => x.Module != module))
        {
            return false;
        }

        // What nothing is written for yet stays as it is.
        if (Writable.FirstOrDefault(x => x.Source == source) is not { } pair)
        {
            return true;
        }

        var policies = PolicyLines.Between(pair, _replayed, _project);

        return policies.ReadsSessionOf(module)
            || source.Model.Properties.Any(x =>
                x.Default?.Session?.Module == module
                && policies.Holds(x.Name)
                && pair.Target.Model.Properties.All(y => y.Name != x.Name)
            );
    }

    private static ChangeLine KeepingLater(string module, string reason) =>
        new(
            string.Empty,
            [
                $"{reason} of this module.",
                "After the change that ends that, write:",
                $"keep module {module}",
            ]
        );

    // A table has rows, so that a view does not take its name before somebody drops it.
    private ChangeLine OverATable(SuccessionStep step)
    {
        var name = step.Entity!.Name;
        var now = _project.Views.Any(x => x.External is null && ViewLines.HasNameOf(x, step.Entity))
            ? "a view"
            : "an external view";

        var had = $"'{name}' had a table of this project, and is {now} now";

        return new ChangeLine(
            "todo",
            step.Lines.Count == 0
                ?
                [
                    $"{had}, which reads a view that is written below. Move the rows that you need, and write 'drop entity {name}'.",
                ]
                :
                [
                    $"{had}. Move the rows that you need, write 'drop entity {name}', and then:",
                    .. step.Lines,
                ]
        );
    }

    private static ChangeLine Forgetting(EntityShape entity) => new($"drop entity {entity.Name}");

    private static ChangeLine Keeping(EntityShape entity)
    {
        var comments = entity.Members.Any(x => x.IsReference)
            ? new[] { "Its foreign keys go; the table and its data stay." }
            : null;

        return new ChangeLine($"keep entity {entity.Name}", comments, $"drop entity {entity.Name}");
    }
}
