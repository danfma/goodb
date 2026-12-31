using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Views;
using DropView = Goodb.Migrations.Changes.DropView;
using DropViewStatement = Goodb.SourceGeneration.Parsing.Migrations.DropView;

namespace Goodb.Migrations.Translation;

/// <summary>
/// The views that the migrations have made so far (099). One that stands in the way of a change is dropped before it, and
/// those that read it before it; each is made again before the SQL of a person or a data statement that follows, or at the
/// end of the migration. So the file does not name the ones that are only made again.
/// </summary>
internal sealed class ViewsInDatabase(
    NamingConvention convention,
    IDatabaseTranslation database,
    IDatabaseEvolution evolution
)
{
    // Those that are there, each after the ones that it reads.
    private readonly List<MadeView> _made = [];

    // What was noted of those that this migration dropped, by their names.
    private Dictionary<string, ViewNote> _notes = new(StringComparer.Ordinal);

    private int _noted;

    // Every materialized one that was there at any moment of this migration, by the name that it has now. Nothing leaves it
    // before the next one begins, so none that a statement drops, or leaves to something else, is forgotten.
    private readonly List<ResolvedView> _keeping = [];

    /// <summary>A note lasts as long as the transaction of its migration.</summary>
    public void BeginMigration()
    {
        _notes.Clear();
        _noted = 0;

        for (var i = 0; i < _made.Count; i++)
        {
            _made[i] = _made[i] with { Rows = RowsKept.BeforeTheMigration };
        }

        _keeping.Clear();
        _made.ForEach(x => Keep(x.View));
    }

    /// <summary>Notes that what runs now may write what a view reads that this migration made.</summary>
    public void RowsMayChange()
    {
        for (var i = 0; i < _made.Count; i++)
        {
            if (_made[i].Rows == RowsKept.Present)
            {
                _made[i] = _made[i] with { Rows = RowsKept.Former };
            }
        }
    }

    /// <summary>Follows the schemas that get another name, with everything that is in them.</summary>
    public void FollowSchemas(IReadOnlyList<DatabaseChange> changes)
    {
        foreach (var rename in changes.OfType<RenameSchema>())
        {
            for (var i = 0; i < _keeping.Count; i++)
            {
                var name = _keeping[i].Name;

                if (name.Schema == rename.From)
                {
                    _keeping[i] = _keeping[i] with { Name = name with { Schema = rename.To } };
                }
            }
        }
    }

    /// <summary>
    /// Ends a migration: asks once whether a table under any materialized view has row level security (<c>ORM699</c>),
    /// whatever the migration did, and only then reads the views again that are behind: those whose rows are from before
    /// something that it wrote after them. One that no migration makes again here waits for the application, as after any
    /// other write.
    /// </summary>
    public IReadOnlyList<DatabaseChange> CatchUp()
    {
        var behind = new List<TableRef>();

        // Each after those that it reads.
        foreach (var made in _made.Where(x => x.View.IsMaterialized))
        {
            var isBehind =
                made.Rows == RowsKept.Former
                || made.Rows == RowsKept.Present && behind.Any(made.View.Reaches);

            if (isBehind)
            {
                behind.Add(made.View.Name);
            }
        }

        // As it is made now, where it is still of the migrations. One that is gone is passed over by the database.
        var asked = _keeping
            .Select(x => _made.Find(y => y.View.Name == x.Name)?.View ?? x)
            .Where(x => x.IsMaterialized)
            .ToList();

        return asked.Count == 0
            ? []
            : [new RefuseRowSecurity(asked), .. behind.Select(x => new RefreshView(x))];
    }

    /// <summary>Drops the views that stand in the way of the changes of a unit.</summary>
    public IReadOnlyList<DatabaseChange> MakeWay(IReadOnlyList<DatabaseChange> changes) =>
        _made.Count == 0
            ? []
            : Drop(view => changes.Any(x => database.StandsInTheWay(view.View, x)));

    /// <summary>Drops every view before SQL that a person wrote to change tables, which is not read.</summary>
    public IReadOnlyList<DatabaseChange> MakeWayForAny() => Drop(_ => true);

    /// <summary>
    /// Leaves a view to something else (<c>external view</c>), as the migrations made it so far: what this one says of it
    /// before is done, and it is of the migrations no more.
    /// </summary>
    /// <param name="unit">The statement.</param>
    /// <param name="view">The view, with its module.</param>
    /// <param name="problem">Why it cannot be left, or null.</param>
    public IReadOnlyList<DatabaseChange> Leave(
        ReplayUnit unit,
        DeclarationName view,
        out string? problem
    )
    {
        problem = null;

        var isOfTheMigrations = unit.Before.Modules.Any(x =>
            x.ModuleName == view.Module && x.Views.Any(y => y.Name == view.Name)
        );

        if (!isOfTheMigrations)
        {
            return [];
        }

        var changes = TakeTo(unit.Before);

        if (_made.RemoveAll(x => x.Name == NameOf(view.Module!, view.Name)) == 0)
        {
            problem =
                $"the view '{view.Name}' does not read what there is here, so it cannot be made before it is left; "
                + "write 'external view' in a migration of its own";
        }

        return changes;
    }

    /// <summary>
    /// Follows what a statement does to the names of the views, takes those that it adopts, and drops those that it drops.
    /// </summary>
    /// <param name="unit">The statements.</param>
    /// <param name="problem">Why one of them cannot be followed, or null.</param>
    public IReadOnlyList<DatabaseChange> Follow(ReplayUnit unit, out string? problem)
    {
        var changes = new List<DatabaseChange>();
        problem = null;

        foreach (var statement in unit.Steps.Select(x => x.Statement).Distinct())
        {
            switch (statement)
            {
                case RenameModule rename:
                    Rename(rename.From.Name, rename.To.Name);
                    break;

                case DeclareView { IsAdopted: true } adopt:
                    if (Adopt(unit.After, NameOf(adopt.View.Module!, adopt.View.Name)) is { } view)
                    {
                        changes.Add(new StatedView(view));
                    }
                    else
                    {
                        problem =
                            $"the view '{adopt.View.Name}' does not read what there is here; write 'adopt view' in a "
                            + "migration of its own";
                    }

                    break;

                // At its place, as what follows may take its name. A later view of that name takes nothing of it.
                case DropViewStatement drop:
                    _notes.Remove(NameOf(drop.View.Module!, drop.View.Name));
                    changes.AddRange(DropForGood(NameOf(drop.View.Module!, drop.View.Name)));
                    break;
            }
        }

        return changes;
    }

    /// <summary>
    /// Takes the views to those of <paramref name="state"/>. One whose query does not fit it yet, as in the middle of a
    /// migration, waits for the end.
    /// </summary>
    public IReadOnlyList<DatabaseChange> TakeTo(SchemaState state)
    {
        if (_made.Count == 0 && state.Modules.All(x => x.Views.Count == 0))
        {
            return [];
        }

        var views = ReplayedViewRules.ViewsOf(state, convention);
        var wanted = views.ToDictionary(x => NameOf(x.Module, x.Model.Name));

        var changes = Drop(x =>
                !wanted.TryGetValue(x.Name, out var view)
                || database.Written(view) != database.Written(x.View)
            )
            .ToList();

        foreach (var view in views)
        {
            var name = NameOf(view.Module, view.Model.Name);
            var at = _made.FindIndex(x => x.Name == name);

            // Its rows stay where they are when its rules alone say something else.
            if (at >= 0)
            {
                changes.AddRange(IndexChanges(_made[at].View, view));
                _made[at] = _made[at] with { View = view };

                continue;
            }

            var note = _notes.TryGetValue(name, out var noted) ? noted : default(ViewNote?);
            _notes.Remove(name);

            changes.AddRange(evolution.SchemaOf(view.Name));

            changes.Add(new MakeView(view, note));

            changes.AddRange(database.IndexesKept(view).Select(x => new CreateIndex(view.Name, x)));

            _made.Add(new MadeView(name, view) { Rows = RowsKept.Present });
            Keep(view);
        }

        return changes;
    }

    private IEnumerable<DatabaseChange> IndexChanges(ResolvedView made, ResolvedView wanted)
    {
        var there = database.IndexesKept(made);
        var asked = database.IndexesKept(wanted);

        string? Written(IndexDef index) => database.Written(wanted.Name, index);

        // One that goes may have the name of one that comes.
        return there
            .Where(x => asked.All(y => Written(y) != Written(x)))
            .Select(DatabaseChange (x) => new DropIndex(wanted.Name, x))
            .Concat(
                asked
                    .Where(x => there.All(y => Written(y) != Written(x)))
                    .Select(x => new CreateIndex(wanted.Name, x))
            );
    }

    // What reads the adopted one was made while it was external, and is read again: from here on it goes before it.
    private ResolvedView? Adopt(SchemaState state, string name)
    {
        var views = ReplayedViewRules.ViewsOf(state, convention);
        var adopted = views.FirstOrDefault(x => NameOf(x.Module, x.Model.Name) == name);

        if (adopted is null)
        {
            return null;
        }

        _made.Add(new MadeView(name, adopted));
        Keep(adopted);

        var ordered = views.Select(MadeAs).OfType<MadeView>().ToList();

        var others = _made.Where(x => ordered.All(y => y.Name != x.Name)).ToList();
        _made.Clear();
        _made.AddRange([.. ordered, .. others]);

        return adopted;
    }

    private void Keep(ResolvedView view)
    {
        if (view.IsMaterialized && _keeping.All(x => x.Name != view.Name))
        {
            _keeping.Add(view);
        }
    }

    // With those that read them, which go first.
    private List<DatabaseChange> Drop(Func<MadeView, bool> goes)
    {
        var going = new List<MadeView>();

        foreach (var view in _made)
        {
            if (goes(view) || going.Any(x => view.View.ReadsViews.Any(y => y.Name == x.View.Name)))
            {
                going.Add(view);
            }
        }

        going.Reverse();
        var changes = new List<DatabaseChange>();

        foreach (var view in going)
        {
            var note = view.IsForgotten ? default(ViewNote?) : ViewNote.From(++_noted);

            if (note is { } noted)
            {
                _notes[view.Name] = noted;
            }

            _made.Remove(view);

            changes.Add(new DropView(view.View, note, [.. _made.Select(x => x.View.Name)]));
        }

        return changes;
    }

    private void Rename(string from, string to)
    {
        string Now(string name) =>
            name.StartsWith(from + ".", StringComparison.Ordinal) ? to + name[from.Length..] : name;

        for (var i = 0; i < _made.Count; i++)
        {
            _made[i] = _made[i] with { Name = Now(_made[i].Name) };
        }

        _notes = _notes.ToDictionary(x => Now(x.Key), x => x.Value, StringComparer.Ordinal);
    }

    private List<DatabaseChange> DropForGood(string name)
    {
        var at = _made.FindIndex(x => x.Name == name);

        if (at < 0)
        {
            return [];
        }

        _made[at] = _made[at] with { IsForgotten = true };

        return Drop(x => x.IsForgotten);
    }

    private static string NameOf(string module, string view) => $"{module}.{view}";

    // One whose text is the same is what the migration says of it, and another one is still what was made.
    private MadeView? MadeAs(ResolvedView view)
    {
        if (_made.Find(x => x.Name == NameOf(view.Module, view.Model.Name)) is not { } made)
        {
            return null;
        }

        return database.Written(view) == database.Written(made.View)
            ? made with
            {
                // Its indexes are no part of the text, and are still those that were made.
                View = view with
                {
                    Indexes = made.View.Indexes,
                },
            }
            : made;
    }

    // What the rows of a materialized view are, to the migration that is translated.
    private enum RowsKept
    {
        BeforeTheMigration,
        Present,
        Former,
    }

    // The name is the one that it has now, and the view as it was made. One that a statement drops is
    // forgotten: nothing of it comes back.
    private sealed record MadeView(string Name, ResolvedView View, bool IsForgotten = false)
    {
        public RowsKept Rows { get; init; } = RowsKept.BeforeTheMigration;
    }
}
