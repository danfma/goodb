using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Planning.Blocking;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// How the views take the names of the entities that left (#308). An entity gives its name up after what refers to it, and
/// a view is declared after those that it reads, so each is a step of its own.
/// </summary>
internal sealed class ViewSuccession
{
    private readonly ViewLines _views;
    private readonly IReadOnlyList<EntityShape> _tables;
    private readonly IReadOnlyList<EntityShape> _held;
    private readonly ReplayedSchema _replayed;
    private readonly SchemaShape _project;
    private readonly HashSet<QualifiedEntityName> _behind;
    private readonly bool _isBlocked;
    private readonly List<ViewStatement> _waiting;
    private readonly List<SuccessionStep> _steps = [];

    /// <param name="views">The views.</param>
    /// <param name="match">The entities of the migrations and of the project.</param>
    /// <param name="blockage">What is not written yet.</param>
    /// <param name="leaving">The entities that leave.</param>
    /// <param name="replayed">What the migrations give.</param>
    /// <param name="project">What the schema declares.</param>
    public ViewSuccession(
        ViewLines views,
        SchemaMatch match,
        Blockage blockage,
        IReadOnlyList<EntityShape> leaving,
        ReplayedSchema replayed,
        SchemaShape project
    )
    {
        _views = views;
        _replayed = replayed;
        _project = project;
        _waiting = [.. views.Declared];
        _isBlocked = blockage.Entities.Count > 0;
        MakingWay = MakingWayFor(match.UnderViews, leaving);

        // One that goes on under another name is no table to drop.
        _tables =
        [
            .. MakingWay.Where(x =>
                views.TakesTheNameOf(x)
                && !x.Model.IsExternal
                && !KeepOrder.IsTakenOver(x, match, blockage)
            ),
        ];

        // What a table refers to is there until a person has dropped the table.
        _held = [.. MakingWay.Where(x => IsHeldBy(_tables, x))];
        _behind = Behind();

        Plan();
    }

    /// <summary>
    /// What has to be gone for the views, each before those that it refers to: the entities whose name one has, and those
    /// that leave and refer to one of them, themselves or through another.
    /// </summary>
    public IReadOnlyList<EntityShape> MakingWay { get; }

    public IReadOnlyList<SuccessionStep> Steps => _steps;

    /// <summary>
    /// Whether a view does not change before a person decides what is left: every one while something is blocked, and
    /// else what reads a name that a table still has, or calls a function that such a view holds. One that the schema
    /// has no more is dropped at the top of the file, and never waits.
    /// </summary>
    public bool Waits(QualifiedEntityName view) => _behind.Contains(view);

    /// <summary>Whether the entity stays until a person drops a table.</summary>
    public bool IsLeft(QualifiedEntityName entity) =>
        _tables.Concat(_held).Any(x => x.QualifiedName == entity);

    private HashSet<QualifiedEntityName> Behind()
    {
        if (_isBlocked)
        {
            return [.. _project.Views.Select(NameOf)];
        }

        var behind = ViewShape.WithReaders(
            _project.Views,
            view => _tables.Concat(_held).Any(x => ViewLines.HasNameOf(view, x))
        );

        // A function that a waiting view calls keeps its parameters and its result, so that no other view calls the new
        // one before that either.
        while (true)
        {
            var held = _replayed
                .Live.Views.Where(x => behind.Any(y => NameOf(y) == NameOf(x)))
                .SelectMany(x => x.Calls)
                .Where(x => IsDeclaredAnew(x.Module, x.Function))
                .ToHashSet();

            var callers = _replayed
                .Live.Views.Concat(_project.Views)
                .Where(x => x.Calls.Any(held.Contains))
                .Select(NameOf)
                .ToHashSet();

            var more = ViewShape.WithReaders(
                _project.Views,
                view => behind.Contains(view) || callers.Contains(NameOf(view))
            );

            if (more.Count == behind.Count)
            {
                return [.. behind.Select(NameOf)];
            }

            behind = more;
        }
    }

    private bool IsDeclaredAnew(string module, string function) =>
        _replayed.FunctionsOf(module).FirstOrDefault(x => x.Name == function) is { } before
        && _project.Module(module)?.Functions.FirstOrDefault(x => x.Name == function) is { } after
        && FunctionText.Signature(before) != FunctionText.Signature(after);

    private static QualifiedEntityName NameOf(ViewShape view) =>
        QualifiedEntityName.From(view.Module, view.Name);

    private void Plan()
    {
        foreach (var entity in MakingWay.Except(_tables))
        {
            MakeWay(entity);
        }

        foreach (var table in _tables)
        {
            Replace(table);
        }

        foreach (var entity in _held.Where(_views.IsForgotten))
        {
            Forget(entity);
        }

        foreach (var statement in _waiting)
        {
            Declare(statement);
        }
    }

    private void MakeWay(EntityShape entity)
    {
        if (!_views.TakesTheNameOf(entity))
        {
            _steps.Add(new SuccessionStep(entity.Module, SuccessionKind.Leaving, [], entity));
        }
        else if (_views.IsForgotten(entity))
        {
            if (!_held.Contains(entity))
            {
                Forget(entity);
            }
        }
        else if (
            entity.Model.IsExternal && MakingWay.Any(x => x != entity && IsHeldBy([entity], x))
        )
        {
            LetGo(entity);
        }
    }

    // A person drops the table, and makes the view at that place: what it may read is there before. One that reads a view
    // whose name is not free yet is written after that one instead.
    private void Replace(EntityShape table)
    {
        var over = _waiting.First(x => ViewLines.HasNameOf(x.View, table));

        var later = ViewShape.WithReaders(
            _project.Views,
            view =>
                _waiting.Any(x => x.View == view)
                && _tables.Any(y => ViewLines.HasNameOf(view, y) || RefersToTheNameOf(y, view))
        );

        var readable = _waiting
            .TakeWhile(x => x != over)
            .Where(x => !later.Contains(x.View))
            .ToList();

        foreach (var statement in readable)
        {
            Declare(statement);
        }

        var readsLater = over.View.Reads.Any(x => later.Any(y => y.Table == x));
        _waiting.RemoveAll(x => readable.Contains(x) || (x == over && !readsLater));

        _steps.Add(
            new SuccessionStep(
                table.Module,
                SuccessionKind.OverTable,
                readsLater ? [] : over.Lines,
                table
            )
        );
    }

    private void Forget(EntityShape entity) =>
        Write(entity.Module, [$"drop entity {entity.Name}"], Waits(entity.QualifiedName));

    // The statement runs nothing. One value is enough of an entity that the next steps take away.
    private void LetGo(EntityShape entity)
    {
        var values = entity.Members.Where(x => !x.IsReference).ToList();

        if (
            (values.Find(x => entity.Key.Contains(x.Name)) ?? values.FirstOrDefault())
            is not { } value
        )
        {
            return;
        }

        var table = DeclarationText.Table(entity.Model);
        var head = table is null ? "external" : $"external {table}";

        Write(
            entity.Module,
            [
                "// Without its references, so that what they go to makes way for a view too.",
                $"{head} entity {entity.Name} {{ {value.Name}: {value.Type} @primary }}",
            ],
            _isBlocked
        );
    }

    private void Declare(ViewStatement statement) =>
        Write(statement.View.Module, statement.Lines, Waits(NameOf(statement.View)));

    private void Write(string module, IReadOnlyList<string> lines, bool isWaiting) =>
        _steps.Add(
            new SuccessionStep(
                module,
                isWaiting ? SuccessionKind.Waiting : SuccessionKind.Written,
                lines,
                Entity: null
            )
        );

    private static IReadOnlyList<EntityShape> MakingWayFor(
        IReadOnlyList<EntityShape> replaced,
        IReadOnlyList<EntityShape> leaving
    )
    {
        var reached = replaced.ToList();

        for (var i = 0; i < reached.Count; i++)
        {
            var target = reached[i].QualifiedName;
            reached.AddRange(leaving.Where(x => x.RefersTo(target)).Except(reached).ToList());
        }

        return KeepOrder.ReferrersFirst(reached);
    }

    private static bool IsHeldBy(IEnumerable<EntityShape> referrers, EntityShape entity) =>
        referrers.Any(x => x != entity && x.RefersTo(entity.QualifiedName));

    private static bool RefersToTheNameOf(EntityShape table, ViewShape view) =>
        table.Members.Any(x =>
            x.IsReference
            && table.TargetOf(x) is var target
            && target.Module == view.Module
            && target.Entity == view.Name
        );
}

/// <summary>What a step of a <see cref="ViewSuccession"/> is.</summary>
internal enum SuccessionKind
{
    /// <summary>An entity leaves, as those do whose name no view has.</summary>
    Leaving,

    /// <summary>Its lines are written.</summary>
    Written,

    /// <summary>Its lines wait for what is left to decide before them.</summary>
    Waiting,

    /// <summary>Its lines wait for a person to drop the table that has the name.</summary>
    OverTable,
}

/// <param name="Module">The module that it is written in.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Lines">What it says; none over a table whose view is written later.</param>
/// <param name="Entity">The entity that leaves, or whose table is to be dropped.</param>
internal sealed record SuccessionStep(
    string Module,
    SuccessionKind Kind,
    IReadOnlyList<string> Lines,
    EntityShape? Entity
);
