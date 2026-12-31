using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Changes;

/// <summary>
/// What a database is asked to remember of a view that is dropped to be made again, as its owner and its privileges: the
/// number of the note, one for each view of a migration.
/// </summary>
internal readonly record struct ViewNote
{
    private ViewNote(int value) => Value = value;

    public int Value { get; }

    public static implicit operator int(ViewNote self) => self.Value;

    public static ViewNote From(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);

        return new ViewNote(value);
    }
}

/// <summary>Drops a view (099), which holds no data: nothing has to be allowed for it.</summary>
/// <param name="view">What the database calls it.</param>
/// <param name="note">Where what a person gave it is noted, or null when it does not come back.</param>
/// <param name="others">The views of the migrations that stay, none of which reads it.</param>
internal sealed class DropView(TableRef view, ViewNote? note, IReadOnlyList<TableRef> others)
    : DatabaseChange
{
    public TableRef View { get; } = view;

    public ViewNote? Note { get; } = note;

    public IReadOnlyList<TableRef> Others { get; } = others;

    public override IEnumerable<string> Schemas => View.Schema is { } schema ? [schema] : [];
}

/// <summary>
/// A view that a migration adopts (099): the database has it, so nothing of it runs, and <c>apply</c> looks for it before
/// the migration runs.
/// </summary>
internal sealed class StatedView(ResolvedView view) : DatabaseChange
{
    public ResolvedView View { get; } = view;

    // Nothing of it runs.
    public override IEnumerable<string> Schemas => [];
}

/// <summary>Makes a view, which is not there.</summary>
/// <param name="view">What the database calls it.</param>
/// <param name="columns">Its columns.</param>
/// <param name="query">What it is read from.</param>
/// <param name="binds">The values that the query is written with.</param>
/// <param name="note">What was noted when it was dropped, or null for a new one.</param>
internal sealed class MakeView(
    TableRef view,
    IReadOnlyList<string> columns,
    SqlStatement query,
    IReadOnlyList<SqlBind> binds,
    ViewNote? note
) : DatabaseChange
{
    public TableRef View { get; } = view;

    public IReadOnlyList<string> Columns { get; } = columns;

    public SqlStatement Query { get; } = query;

    public IReadOnlyList<SqlBind> Binds { get; } = binds;

    public ViewNote? Note { get; } = note;

    public override IEnumerable<string> Schemas => View.Schema is { } schema ? [schema] : [];
}
