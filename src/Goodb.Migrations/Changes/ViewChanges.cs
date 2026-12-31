using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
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

/// <summary>Drops a view (099), which holds no data of its own: nothing has to be allowed for it.</summary>
/// <param name="made">The view, as it was made.</param>
/// <param name="note">Where what a person gave it is noted, or null when it does not come back.</param>
/// <param name="others">The views of the migrations that stay, none of which reads it.</param>
internal sealed class DropView(ResolvedView made, ViewNote? note, IReadOnlyList<TableRef> others)
    : DatabaseChange
{
    public ResolvedView Made { get; } = made;

    public TableRef View => Made.Name;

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
/// <param name="wanted">The view.</param>
/// <param name="note">What was noted when it was dropped, or null for a new one.</param>
internal sealed class MakeView(ResolvedView wanted, ViewNote? note) : DatabaseChange
{
    public ResolvedView Wanted { get; } = wanted;

    public TableRef View => Wanted.Name;

    public ViewNote? Note { get; } = note;

    // One that keeps its rows reads them now, and has to read all of them.
    public override bool TouchesRows => Wanted.IsMaterialized;

    public override IEnumerable<string> Schemas => View.Schema is { } schema ? [schema] : [];
}

/// <summary>
/// Reads the rows of a materialized view again (099): of one that the same migration made before something that may have
/// written what it reads.
/// </summary>
/// <param name="view">What the database calls it.</param>
internal sealed class RefreshView(TableRef view) : DatabaseChange
{
    public TableRef View { get; } = view;

    // As when it was made.
    public override bool TouchesRows => true;

    public override IEnumerable<string> Schemas => View.Schema is { } schema ? [schema] : [];
}

/// <summary>
/// Fails where a table under a materialized view that is there has row level security (099, <c>ORM699</c>): the view would
/// go on showing the rows of every tenant. It is the last question of a migration, whatever the migration did, and the first
/// one too of a migration without a transaction.
/// </summary>
/// <param name="views">Every view that may be there: each that the schema has at any moment of the migration.</param>
internal sealed class RefuseRowSecurity(IReadOnlyList<ResolvedView> views) : DatabaseChange
{
    public IReadOnlyList<ResolvedView> Views { get; } = views;

    /// <summary>When it is asked, which the message depends on.</summary>
    public RowSecurityAsked Asked { get; init; } = RowSecurityAsked.InTransaction;

    // It changes nothing.
    public override IEnumerable<string> Schemas => [];
}
