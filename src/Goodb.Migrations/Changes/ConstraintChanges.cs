using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Changes;

/// <summary>A change of one constraint or foreign key of a table.</summary>
internal abstract class ConstraintChange : DatabaseChange
{
    protected ConstraintChange(TableRef table)
    {
        ArgumentNullException.ThrowIfNull(table);

        Table = table;
    }

    public TableRef Table { get; }

    public override IEnumerable<string> Schemas => Table.Schema is { } schema ? [schema] : [];

    // A key is added, removed or changed by hand (031, "Members"); only its name changes here.
    protected static ConstraintDef NotAKey(ConstraintDef constraint) =>
        constraint.Kind == ConstraintIrKind.PrimaryKey
            ? throw new ArgumentException("A change of the primary key is written by hand.")
            : Whole(constraint);

    protected static ConstraintDef Whole(ConstraintDef constraint)
    {
        ArgumentNullException.ThrowIfNull(constraint);

        var lacksColumns =
            constraint.Kind != ConstraintIrKind.Check && constraint.Columns.Count == 0;

        var lacksCondition =
            constraint.Kind is ConstraintIrKind.Check or ConstraintIrKind.Regex
            && constraint.Condition is null;

        return lacksColumns || lacksCondition
            ? throw new ArgumentException($"'{constraint.Name}' holds a row to nothing.")
            : constraint;
    }

    protected static string AnotherName(string current, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return current != name
            ? name
            : throw new ArgumentException($"'{name}' cannot be renamed to itself.");
    }
}

internal sealed class AddConstraint : ConstraintChange
{
    public AddConstraint(TableRef table, ConstraintDef constraint)
        : base(table) => Constraint = NotAKey(constraint);

    public ConstraintDef Constraint { get; }

    // A check written in SQL is opaque and may invoke a user function over every existing row (082).
    public override bool TouchesRows => Constraint.Condition is SqlCondition;
}

/// <summary>Removes a constraint that the files declare, which destroys nothing.</summary>
internal sealed class DropConstraint : ConstraintChange
{
    public DropConstraint(TableRef table, ConstraintDef constraint, bool othersRemain = false)
        : base(table)
    {
        ArgumentNullException.ThrowIfNull(constraint);

        if (othersRemain && constraint.Kind != ConstraintIrKind.Unique)
        {
            throw new ArgumentException($"Only a 'unique' stands for others: '{constraint.Name}'.");
        }

        Constraint = NotAKey(constraint);
        OthersRemain = othersRemain;
    }

    public ConstraintDef Constraint { get; }

    /// <summary>
    /// Whether another <c>unique</c> over the same columns stays. PostgreSQL then has one constraint for both, so what
    /// is removed is there only in a database that an earlier version made.
    /// </summary>
    public bool OthersRemain { get; }
}

/// <summary><c>remove constraint "…"</c>: by its name in the database, if it is there.</summary>
internal sealed class DropConstraintByName : ConstraintChange
{
    public DropConstraintByName(TableRef table, string name)
        : base(table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Name = name;
    }

    public string Name { get; }
}

/// <summary>Renames a constraint: <see cref="Constraint"/> is what it is now, with its name and its columns.</summary>
internal sealed class RenameConstraint : ConstraintChange
{
    public RenameConstraint(TableRef table, ConstraintDef constraint, string name)
        : base(table)
    {
        Constraint = Whole(constraint);
        Name = AnotherName(constraint.Name, name);
    }

    public ConstraintDef Constraint { get; }

    public string Name { get; }
}

internal sealed class AddForeignKey : ConstraintChange
{
    public AddForeignKey(TableRef table, ForeignKeyDef foreignKey)
        : base(table)
    {
        ArgumentNullException.ThrowIfNull(foreignKey);

        ForeignKey = foreignKey;
    }

    public ForeignKeyDef ForeignKey { get; }

    /// <summary>
    /// The forced tables among the referencing and referenced tables whose <c>FORCE</c> is lifted around the
    /// validation scan inside the migration transaction (082).
    /// </summary>
    public IReadOnlyList<TableRef> ForcedTables { get; init; } = [];
}

/// <summary>Removes a foreign key, if it is there.</summary>
internal sealed class DropForeignKey : ConstraintChange
{
    public DropForeignKey(TableRef table, ForeignKeyDef foreignKey)
        : base(table)
    {
        ArgumentNullException.ThrowIfNull(foreignKey);

        ForeignKey = foreignKey;
    }

    public ForeignKeyDef ForeignKey { get; }
}

/// <summary>
/// Changes when a foreign key is checked, and nothing else of it (097): what a database that was taken over has there and
/// no migration says, as an <c>ON DELETE</c>, stays.
/// </summary>
internal sealed class RetimeForeignKey : ConstraintChange
{
    public RetimeForeignKey(TableRef table, ForeignKeyDef foreignKey, ForeignKeyCheckTime time)
        : base(table)
    {
        ArgumentNullException.ThrowIfNull(foreignKey);

        ForeignKey = foreignKey;
        Time = time;
    }

    /// <summary>The key as it is now.</summary>
    public ForeignKeyDef ForeignKey { get; }

    public ForeignKeyCheckTime Time { get; }
}

internal sealed class RenameForeignKey : ConstraintChange
{
    public RenameForeignKey(TableRef table, ForeignKeyDef foreignKey, string name)
        : base(table)
    {
        ForeignKey = foreignKey;
        Name = AnotherName(foreignKey.Name, name);
    }

    public ForeignKeyDef ForeignKey { get; }

    public string Name { get; }
}
