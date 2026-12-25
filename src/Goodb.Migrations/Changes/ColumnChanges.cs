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
}

/// <summary>
/// Adds a column. <see cref="ExistingRows"/> fills the rows that are there and leaves no default of its own; without
/// it they take the default of the column, or <c>NULL</c>. A column of the primary key, or one that the database
/// numbers, is a change of key, which no operation makes.
/// </summary>
internal sealed class AddColumn : ColumnChange
{
    public AddColumn(TableRef table, ColumnDef column, string? existingRows = null)
        : base(table, column.Name)
    {
        if (column.PrimaryKey || column.IsGenerated)
        {
            throw new ArgumentException(
                $"'{column.Name}' is a key or is numbered by the database: a change of key is written by hand."
            );
        }

        if (existingRows is { Length: 0 })
        {
            throw new ArgumentException("A value for existing rows cannot be empty.");
        }

        Definition = column;
        ExistingRows = existingRows;
    }

    public ColumnDef Definition { get; }

    /// <summary>A literal as <see cref="ColumnDef.Default"/> holds one, or <see langword="null"/>.</summary>
    public string? ExistingRows { get; }
}

internal sealed class DropColumn(TableRef table, string column) : ColumnChange(table, column)
{
    public override string Deletes =>
        $"column {(Table.Schema is null ? "" : $"\"{Table.Schema}\".")}\"{Table.Name}\".\"{Column}\"";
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
/// <c>Float</c> to <c>Double</c>, <c>Char</c> to <c>String</c>, and <c>Int</c> or <c>Long</c> to <c>Decimal</c>.
/// Any other is written by hand.
/// </summary>
internal sealed class ChangeColumnType : ColumnChange
{
    private static readonly (string From, string To)[] Steps =
    [
        ("Byte", "Short"),
        ("Short", "Int"),
        ("Int", "Long"),
        ("Float", "Double"),
        ("Char", "String"),
    ];

    public ChangeColumnType(TableRef table, string column, GoodbType from, GoodbType to)
        : base(table, column)
    {
        if (!Widens(from, to))
        {
            throw new ArgumentException(
                $"A column of {from.Name} does not widen to {to.Name}: the change is written with 'declare'."
            );
        }

        From = from;
        To = to;
    }

    public GoodbType From { get; }

    public GoodbType To { get; }

    private static bool Widens(GoodbType from, GoodbType to)
    {
        if (from.Name is "Int" or "Long" && to.Name == "Decimal")
        {
            return true;
        }

        var reached = from.Name;

        foreach (var step in Steps)
        {
            if (step.From == reached)
            {
                reached = step.To;

                if (reached == to.Name)
                {
                    return true;
                }
            }
        }

        return false;
    }
}

/// <summary>Sets, changes or drops the default of a column.</summary>
internal sealed class ChangeColumnDefault : ColumnChange
{
    public ChangeColumnDefault(TableRef table, string column, string? before, string? after)
        : base(table, column)
    {
        if (before == after)
        {
            throw new ArgumentException($"The default of '{column}' does not change.");
        }

        Default = after;
    }

    /// <summary>The new default, or <see langword="null"/> for none.</summary>
    public string? Default { get; }
}

/// <summary>Makes a column required, after filling its <c>NULL</c>s with <see cref="ExistingRows"/> if it is given.</summary>
internal sealed class RequireColumn : ColumnChange
{
    public RequireColumn(TableRef table, string column, string? existingRows = null)
        : base(table, column)
    {
        if (existingRows is { Length: 0 })
        {
            throw new ArgumentException("A value for existing rows cannot be empty.");
        }

        ExistingRows = existingRows;
    }

    public string? ExistingRows { get; }
}

internal sealed class MakeColumnOptional(TableRef table, string column)
    : ColumnChange(table, column);
