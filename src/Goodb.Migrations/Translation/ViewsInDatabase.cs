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

    /// <summary>A note lasts as long as the transaction of its migration.</summary>
    public void BeginMigration()
    {
        _notes.Clear();
        _noted = 0;
    }

    /// <summary>Drops the views that stand in the way of the changes of a unit.</summary>
    public IReadOnlyList<DatabaseChange> MakeWay(IReadOnlyList<DatabaseChange> changes) =>
        _made.Count == 0
            ? []
            : Drop(view => changes.Any(x => database.StandsInTheWay(view.View, x)));

    /// <summary>Drops every view before SQL that a person wrote to change tables, which is not read.</summary>
    public IReadOnlyList<DatabaseChange> MakeWayForAny() => Drop(_ => true);

    /// <summary>Follows what a statement does to the names of the views.</summary>
    public void Follow(ReplayUnit unit)
    {
        foreach (var statement in unit.Steps.Select(x => x.Statement).Distinct())
        {
            switch (statement)
            {
                case RenameModule rename:
                    Rename(rename.From.Name, rename.To.Name);
                    break;

                // A later one of its name is another view, which takes nothing of it.
                case DropViewStatement drop:
                    _notes.Remove(NameOf(drop.View.Module!, drop.View.Name));
                    ForgetWhatIsThere(NameOf(drop.View.Module!, drop.View.Name));
                    break;
            }
        }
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

        var views = ReplayedViewRules.EntitiesOf(state, convention).Views.Views;
        var wanted = views.ToDictionary(x => NameOf(x.Module, x.Model.Name));

        var changes = Drop(x =>
                x.IsForgotten
                || !wanted.TryGetValue(x.Name, out var view)
                || database.Written(view) != database.Written(x.View)
            )
            .ToList();

        foreach (var view in views)
        {
            var name = NameOf(view.Module, view.Model.Name);

            if (_made.Any(x => x.Name == name))
            {
                continue;
            }

            var note = _notes.TryGetValue(name, out var noted) ? noted : default(ViewNote?);
            _notes.Remove(name);

            changes.AddRange(evolution.SchemaOf(view.Name));

            changes.Add(new MakeView(view.Name, view.Columns, view.Statement, view.Binds, note));

            _made.Add(new MadeView(name, view));
        }

        return changes;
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
            var note = view.IsForgotten ? default(ViewNote?) : ViewNote.From(_noted++);

            if (note is { } noted)
            {
                _notes[view.Name] = noted;
            }

            changes.Add(new DropView(view.View.Name, note));
            _made.Remove(view);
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

    private void ForgetWhatIsThere(string name)
    {
        var at = _made.FindIndex(x => x.Name == name);

        if (at >= 0)
        {
            _made[at] = _made[at] with { IsForgotten = true };
        }
    }

    private static string NameOf(string module, string view) => $"{module}.{view}";

    // The name is the one that it has now, and the view as it was made. One that a statement dropped is there until the
    // next change, and is forgotten.
    private sealed record MadeView(string Name, ResolvedView View, bool IsForgotten = false);
}
