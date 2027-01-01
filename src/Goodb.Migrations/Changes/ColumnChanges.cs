using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Changes;

/// <summary>A change of one column of a table.</summary>
internal abstract class ColumnChange : DatabaseChange
{
    protected ColumnChange(TableRef table, string column)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(column);

        Table = table;
        Column = column;
    }

    public TableRef Table { get; }

    public string Column { get; }

    public override IEnumerable<string> Schemas => Table.Schema is { } schema ? [schema] : [];
}

/// <summary>
/// Adds a column. <see cref="ExistingRows"/> fills the rows that are there and leaves no default of its own; without
/// it they take the default of the column, or <c>NULL</c>. A column of the primary key, or one that the database
/// numbers, is a change of key, which no operation makes.
/// </summary>
internal sealed class AddColumn : ColumnChange
{
    public AddColumn(TableRef table, ColumnDef column, ColumnLiteral? existingRows = null)
        : base(table, column.Name)
    {
        if (column.PrimaryKey || column.IsGenerated)
        {
            throw new ArgumentException(
                $"'{column.Name}' is a key or is numbered by the database: a change of key is written by hand."
            );
        }

        Definition = column;
        ExistingRows = existingRows;
    }

    public ColumnDef Definition { get; }

    /// <summary>A literal as <see cref="ColumnDef.Default"/> holds one, or <see langword="null"/>.</summary>
    public ColumnLiteral? ExistingRows { get; }

    // Adding a column whose default calls a function evaluates that function for each existing row (082).
    public override bool TouchesRows => ExistingRows is null && Definition.CallDefault is not null;
}

internal sealed class DropColumn(TableRef table, string column) : ColumnChange(table, column)
{
    /// <summary>Whether the database computes the column from the others (116), so that nothing goes with it.</summary>
    public bool IsComputed { get; init; }

    public override string? Deletes =>
        IsComputed
            ? null
            : $"column {(Table.Schema is null ? "" : $"\"{Table.Schema}\".")}\"{Table.Name}\".\"{Column}\"";
}

internal sealed class RenameColumn : ColumnChange
{
    public RenameColumn(TableRef table, string column, string name)
        : base(table, column)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (column == name)
        {
            throw new ArgumentException($"Column '{column}' cannot be renamed to itself.");
        }

        Name = name;
    }

    public string Name { get; }
}

/// <summary>
/// Widens the type of a column (031, "Members"): <c>Byte</c> to <c>Short</c> to <c>Int</c> to <c>Long</c>,
/// <c>Float</c> to <c>Double</c>, <c>Char</c> to <c>String</c>, and <c>Int</c> or <c>Long</c> to <c>Decimal</c>; or gives
/// it another type of PostgreSQL that refuses and loses no value (044). Any other is written by hand.
/// </summary>
internal sealed class ChangeColumnType : ColumnChange
{
    public ChangeColumnType(TableRef table, ColumnDef before, ColumnDef after)
        : base(table, after.Name)
    {
        var (from, to) = (before.DslType.Name, after.DslType.Name);
        var changes = from != to || before.ColumnType != after.ColumnType;

        if (!changes || !TypeWidening.Allows(from, to))
        {
            throw new ArgumentException(
                $"A column of {from} does not widen to {to}: the change is written with 'declare'."
            );
        }

        if (!ColumnTypeChange.Allows(to, before.ColumnType, after.ColumnType))
        {
            throw new ArgumentException(
                $"A column of {ColumnTypeChange.Named(from, before.ColumnType)} type does not take "
                    + $"{ColumnTypeChange.Named(to, after.ColumnType)} type: the change is written with 'declare'."
            );
        }

        Before = before;
        After = after;
    }

    public ColumnDef Before { get; }

    public ColumnDef After { get; }
}

/// <summary>Sets, changes or drops the default of a column.</summary>
internal sealed class ChangeColumnDefault : ColumnChange
{
    public ChangeColumnDefault(
        TableRef table,
        string column,
        ColumnLiteral? before,
        ColumnLiteral? after
    )
        : base(table, column)
    {
        if (before == after)
        {
            throw new ArgumentException($"The default of '{column}' does not change.");
        }

        Default = after;
    }

    /// <summary>The new default, or <see langword="null"/> for none.</summary>
    public ColumnLiteral? Default { get; }
}

/// <summary>Fills the <c>NULL</c>s of a column that stays optional.</summary>
internal sealed class FillColumn : ColumnChange
{
    public FillColumn(TableRef table, string column, ColumnLiteral existingRows)
        : base(table, column) => ExistingRows = existingRows;

    public ColumnLiteral ExistingRows { get; }

    /// <summary>Whether the table has <c>FORCE ROW LEVEL SECURITY</c> when the fill runs (082).</summary>
    public bool IsForced { get; init; }

    public override bool TouchesRows => true;
}

/// <summary>Makes a column required, after filling its <c>NULL</c>s with <see cref="ExistingRows"/> if it is given.</summary>
internal sealed class RequireColumn : ColumnChange
{
    public RequireColumn(TableRef table, string column, ColumnLiteral? existingRows = null)
        : base(table, column) => ExistingRows = existingRows;

    public ColumnLiteral? ExistingRows { get; }

    /// <summary>Whether the table has <c>FORCE ROW LEVEL SECURITY</c> when the fill runs (082).</summary>
    public bool IsForced { get; init; }

    public override bool TouchesRows => ExistingRows is not null;
}

internal sealed class MakeColumnOptional(TableRef table, string column)
    : ColumnChange(table, column);

/// <summary>Gives a column a default of the session (041) or of a function (066), or takes it away.</summary>
internal sealed class ChangeStandingDefault : ColumnChange
{
    public ChangeStandingDefault(TableRef table, ColumnDef after)
        : base(table, after.Name) => Definition = after;

    public ColumnDef Definition { get; }
}

/// <summary>
/// A column that <c>adopt</c> says of a table (116): the database computes and keeps it already. Nothing makes it, and
/// <c>apply</c> looks for it before the migration runs.
/// </summary>
internal sealed class StatedColumn(TableRef table, ColumnDef column) : DatabaseChange
{
    public TableRef Table { get; } = table;

    public ColumnDef Column { get; } = column;

    // Nothing of it runs.
    public override IEnumerable<string> Schemas => [];
}
