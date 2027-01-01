using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Planning.Blocking;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// How the views take the names of the entities that left (#308). An entity gives its name up after what refers to it, and
/// a view is declared after those that it reads, so each is a step of its own.
/// </summary>
internal sealed class ViewSuccession
{
    private const string ForTheViews = "so that what they go to makes way for a view too";

    private readonly ViewLines _views;
    private readonly IReadOnlyList<EntityShape> _tables;
    private readonly IReadOnlyList<EntityShape> _held;
    private readonly SchemaShape _project;
    private readonly IReadOnlySet<QualifiedEntityName> _behind;
    private readonly IReadOnlyList<EntityShape> _takenOver;
    private readonly HashSet<EntityShape> _letGo = [];
    private readonly HashSet<EntityShape> _left = [];
    private readonly List<SuccessionStep> _last = [];
    private readonly bool _isBlocked;
    private readonly List<ViewStatement> _waiting;
    private readonly List<SuccessionStep> _steps = [];

    /// <param name="views">The views.</param>
    /// <param name="match">The entities of the migrations and of the project.</param>
    /// <param name="blockage">What is not written yet.</param>
    /// <param name="leaving">The entities that leave.</param>
    /// <param name="project">What the schema declares.</param>
    public ViewSuccession(
        ViewLines views,
        SchemaMatch match,
        Blockage blockage,
        IReadOnlyList<EntityShape> leaving,
        SchemaShape project
    )
    {
        _views = views;
        _project = project;
        _waiting = [.. views.Declared];
        _isBlocked = blockage.Entities.Count > 0;
        var reached = MakingWayFor(match.UnderViews, leaving);

        // A table that no view has the name of is kept, and refers to nothing from then on: it orders nothing else.
        var kept = reached.Where(x => !x.Model.IsExternal && !views.TakesTheNameOf(x)).ToList();

        MakingWay = [.. kept, .. KeepOrder.ReferrersFirst(reached.Except(kept))];
        _takenOver = [.. MakingWay.Where(x => KeepOrder.IsTakenOver(x, match, blockage))];

        // One that goes on under another name is no table to drop.
        _tables =
        [
            .. MakingWay.Where(x =>
                views.TakesTheNameOf(x) && !x.Model.IsExternal && !_takenOver.Contains(x)
            ),
        ];

        // What a table refers to is there until a person has dropped the table.
        _held = [.. MakingWay.Where(x => IsHeldBy(_tables, x))];
        _behind = _isBlocked ? project.Views.Select(NameOf).ToHashSet() : match.ViewsBehindATable;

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

    private bool IsForgotten(EntityShape entity) =>
        _views.IsForgotten(entity) && !_takenOver.Contains(entity);

    private static QualifiedEntityName NameOf(ViewShape view) =>
        QualifiedEntityName.From(view.Module, view.Name);

    private void Plan()
    {
        // The tables whose names no view has are kept before all else, which what refers to them does not stop: each has
        // the columns of its references from what they name while that is still declared, and no longer refers to what is
        // dropped or declared anew.
        foreach (
            var table in MakingWay.Where(x => !x.Model.IsExternal && !_views.TakesTheNameOf(x))
        )
        {
            Leave(table, _steps);
        }

        // What refers to an entity lets go of it before that is taken away, and before a table is to be dropped.
        var releasing = _waiting.Where(LetsGoOfAnEntity).ToList();

        foreach (var statement in releasing)
        {
            Declare(statement);
        }

        _waiting.RemoveAll(releasing.Contains);

        foreach (var entity in MakingWay.Except(_tables))
        {
            MakeWay(entity);
        }

        foreach (var table in _tables)
        {
            Replace(table);
        }

        foreach (var entity in _held.Where(IsForgotten))
        {
            Forget(entity);
        }

        foreach (var statement in _waiting)
        {
            Declare(statement);
        }

        _steps.AddRange(_last);
    }

    // An external view that is there and refers to what makes way no longer. One that waits, or reads what is still to be
    // declared, stays at its place.
    private bool LetsGoOfAnEntity(ViewStatement statement) =>
        _views.Known(statement.View)?.External is { } before
        && !Waits(NameOf(statement.View))
        && !_tables.Any(x => ViewLines.HasNameOf(statement.View, x))
        && !statement.View.Reads.Any(x => _waiting.Any(y => y.View.Table == x))
        && MakingWay.Any(x =>
            before.RefersTo(x.QualifiedName)
            && statement.View.External?.RefersTo(x.QualifiedName) != true
        );

    // An external entity is dropped, which nothing may refer to then: a view that is still to be declared may until it is,
    // and so may what leaves after all of them. A table is kept, which what refers to it does not stop.
    private bool LeavesLast(EntityShape entity) =>
        entity.Model.IsExternal
        && (
            _waiting.Any(x =>
                _views.Known(x.View)?.External?.RefersTo(entity.QualifiedName) == true
            ) || _last.Any(x => x.Entity!.RefersTo(entity.QualifiedName))
        );

    private void MakeWay(EntityShape entity)
    {
        if (!_views.TakesTheNameOf(entity))
        {
            Leave(entity, LeavesLast(entity) ? _last : _steps);
        }
        else if (IsForgotten(entity))
        {
            if (!_held.Contains(entity))
            {
                // Of two that refer to each other, the other one comes later: one of them lets go first.
                foreach (
                    var referrer in MakingWay
                        .SkipWhile(x => x != entity)
                        .Where(x =>
                            x != entity && !_left.Contains(x) && x.RefersTo(entity.QualifiedName)
                        )
                )
                {
                    if (!_views.TakesTheNameOf(referrer))
                    {
                        // It is dropped, which the entity has to let go of it for.
                        if (entity.RefersTo(referrer.QualifiedName))
                        {
                            LetGo(entity, "so that what they go to can leave");
                        }

                        Leave(referrer, _steps);
                    }
                    else if (referrer.Model.IsExternal)
                    {
                        LetGo(referrer, ForTheViews);
                    }
                }

                Forget(entity);
            }
        }
        else if (
            entity.Model.IsExternal && MakingWay.Any(x => x != entity && IsHeldBy([entity], x))
        )
        {
            LetGo(entity, ForTheViews);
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
            .Where(x => !(later.Contains(x.View) && Waits(NameOf(x.View))))
            .ToList();

        foreach (var statement in readable)
        {
            Declare(statement);
        }

        _waiting.RemoveAll(readable.Contains);

        // What has been declared by now is not below.
        var readsLater = over.View.Reads.Any(x => later.Any(y => y.Table == x && !IsDeclared(y)));

        if (!readsLater)
        {
            _waiting.Remove(over);
        }

        _steps.Add(
            new SuccessionStep(
                table.Module,
                SuccessionKind.OverTable,
                readsLater ? [] : over.Lines,
                table
            )
        );
    }

    private bool IsDeclared(ViewShape view) =>
        _views.Declared.Any(x => x.View == view) && _waiting.All(x => x.View != view);

    private void Leave(EntityShape entity, List<SuccessionStep> steps)
    {
        if (_left.Add(entity))
        {
            steps.Add(new SuccessionStep(entity.Module, SuccessionKind.Leaving, [], entity));
        }
    }

    private void Forget(EntityShape entity) =>
        Write(entity.Module, [$"drop entity {entity.Name}"], Waits(entity.QualifiedName));

    // The statement runs nothing. The whole key stays, as what refers to the entity has the columns of its parts.
    private void LetGo(EntityShape entity, string why)
    {
        var key = entity.Key.Select(entity.Member).ToList();

        // One that goes on under another name is not declared again, and a key that holds a reference cannot stay.
        if (
            _takenOver.Contains(entity)
            || key.Count == 0
            || key.Any(x => x is null || x.IsReference)
            || !_letGo.Add(entity)
        )
        {
            return;
        }

        var model = entity.Model;
        // Null where the member that is the key says so itself.
        var rule = model.Constraints.FirstOrDefault(x => x.Kind == ConstraintKind.Primary);
        var members = key.Select(x => ViewLines.Written(DeclarationText.Member(model, x!.Name)));
        var table = DeclarationText.Table(model);
        var head = $"{(table is null ? "external" : $"external {table}")} entity {entity.Name} {{";

        IReadOnlyList<string> declaration =
            rule is null || DeclarationText.IsWrittenOnMember(model, rule)
                ? [$"{head} {string.Join(" ", members)} }}"]
                :
                [
                    head,
                    .. members.Select(x => "  " + x),
                    "  rules {",
                    "    " + DeclarationText.OfEntity(rule, entity.Key),
                    "  }",
                    "}",
                ];

        Write(entity.Module, [$"// Without its references, {why}.", .. declaration], _isBlocked);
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
