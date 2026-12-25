using Goodb.SourceGeneration.Ir;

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

    // A key is added, removed or changed by hand (031, "Members"); only its name changes here.
    protected static ConstraintDef NotAKey(ConstraintDef constraint) =>
        constraint.Kind == ConstraintIrKind.PrimaryKey
            ? throw new ArgumentException("A change of the primary key is written by hand.")
            : constraint;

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
}

/// <summary>Removes a constraint that the files declare, which destroys nothing.</summary>
internal sealed class DropConstraint : ConstraintChange
{
    public DropConstraint(TableRef table, ConstraintDef constraint, bool othersRemain = false)
        : base(table)
    {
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
        Constraint = constraint;
        Name = AnotherName(constraint.Name, name);
    }

    public ConstraintDef Constraint { get; }

    public string Name { get; }
}

internal sealed class AddForeignKey(TableRef table, ForeignKeyDef foreignKey)
    : ConstraintChange(table)
{
    public ForeignKeyDef ForeignKey { get; } = foreignKey;
}

/// <summary>Removes a foreign key, if it is there.</summary>
internal sealed class DropForeignKey(TableRef table, ForeignKeyDef foreignKey)
    : ConstraintChange(table)
{
    public ForeignKeyDef ForeignKey { get; } = foreignKey;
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
