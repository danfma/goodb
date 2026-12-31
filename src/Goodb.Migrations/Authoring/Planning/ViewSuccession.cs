using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Planning.Blocking;
using Goodb.Migrations.Authoring.Writing;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// How the views take the names of the entities that left (#308). An entity gives its name up after what refers to it, and
/// a view is declared after those that it reads, so each is a step of its own.
/// </summary>
internal sealed class ViewSuccession
{
    private readonly ViewLines _views;
    private readonly IReadOnlyList<EntityShape> _tables;
    private readonly List<ViewStatement> _waiting;
    private readonly List<SuccessionStep> _steps = [];
    private bool _isDecided;

    /// <param name="views">The views.</param>
    /// <param name="match">The entities of the migrations and of the project.</param>
    /// <param name="blockage">What is not written yet.</param>
    /// <param name="leaving">The entities that leave.</param>
    public ViewSuccession(
        ViewLines views,
        SchemaMatch match,
        Blockage blockage,
        IReadOnlyList<EntityShape> leaving
    )
    {
        _views = views;
        _waiting = [.. views.Declared];
        _isDecided = blockage.Entities.Count == 0;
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

        Plan();
    }

    /// <summary>
    /// What has to be gone for the views, each before those that it refers to: the entities whose name one has, and those
    /// that leave and refer to one of them, themselves or through another.
    /// </summary>
    public IReadOnlyList<EntityShape> MakingWay { get; }

    public IReadOnlyList<SuccessionStep> Steps => _steps;

    private void Plan()
    {
        // What a table refers to is there until a person has dropped the table.
        var held = MakingWay.Where(x => IsHeldBy(_tables, x)).ToList();

        foreach (var entity in MakingWay.Except(_tables))
        {
            MakeWay(entity, held);
        }

        foreach (var table in _tables)
        {
            Replace(table);
        }

        foreach (var entity in held.Where(_views.IsForgotten))
        {
            Forget(entity);
        }

        foreach (var statement in _waiting)
        {
            Declare(statement);
        }
    }

    private void MakeWay(EntityShape entity, IReadOnlyList<EntityShape> held)
    {
        if (!_views.TakesTheNameOf(entity))
        {
            _steps.Add(new SuccessionStep(entity.Module, SuccessionKind.Leaving, [], entity));
        }
        else if (_views.IsForgotten(entity))
        {
            if (!held.Contains(entity))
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

    // A person drops the table, and makes the view at that place: what it may read is there before.
    private void Replace(EntityShape table)
    {
        var over = _waiting.First(x => ViewLines.HasNameOf(x.View, table));

        var readable = _waiting
            .TakeWhile(x => x != over)
            .Where(x =>
                !_tables.Any(y => ViewLines.HasNameOf(x.View, y) || RefersToTheNameOf(y, x.View))
            )
            .ToList();

        foreach (var statement in readable)
        {
            Declare(statement);
        }

        _waiting.RemoveAll(x => x == over || readable.Contains(x));
        _steps.Add(new SuccessionStep(table.Module, SuccessionKind.OverTable, over.Lines, table));
        _isDecided = false;
    }

    private void Forget(EntityShape entity) => Write(entity.Module, [$"drop entity {entity.Name}"]);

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
            ]
        );
    }

    private void Declare(ViewStatement statement) => Write(statement.View.Module, statement.Lines);

    private void Write(string module, IReadOnlyList<string> lines) =>
        _steps.Add(
            new SuccessionStep(
                module,
                _isDecided ? SuccessionKind.Written : SuccessionKind.Waiting,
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
/// <param name="Lines">What it says.</param>
/// <param name="Entity">The entity that leaves, or whose table is to be dropped.</param>
internal sealed record SuccessionStep(
    string Module,
    SuccessionKind Kind,
    IReadOnlyList<string> Lines,
    EntityShape? Entity
);
