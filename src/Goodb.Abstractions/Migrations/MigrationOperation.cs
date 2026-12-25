using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Goodb.Abstractions.Migrations;

/// <summary>
/// A dialect-neutral schema-evolution operation (Feature 014). The diff produces a list of these; the
/// runtime per-dialect renderer turns each into provider DDL at apply / dry-run time. Closed set for the
/// prototype. Additive ops are non-destructive; drops are flagged <see cref="IsDestructive"/>.
/// The polymorphic discriminator (<c>op</c>) keeps the on-disk artifact stable and source-gen friendly.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "op")]
[JsonDerivedType(typeof(CreateSchemaOperation), "createSchema")]
[JsonDerivedType(typeof(CreateTableOperation), "createTable")]
[JsonDerivedType(typeof(DropTableOperation), "dropTable")]
[JsonDerivedType(typeof(AddColumnOperation), "addColumn")]
[JsonDerivedType(typeof(DropColumnOperation), "dropColumn")]
[JsonDerivedType(typeof(AddConstraintOperation), "addConstraint")]
[JsonDerivedType(typeof(DropConstraintOperation), "dropConstraint")]
[JsonDerivedType(typeof(RenameConstraintOperation), "renameConstraint")]
[JsonDerivedType(typeof(SetDefaultOperation), "setDefault")]
public abstract record MigrationOperation
{
    private protected MigrationOperation() { }

    /// <summary>Whether this operation can lose data (drops) and must be gated at apply time.</summary>
    public abstract bool IsDestructive { get; }
}

/// <summary>Create a database schema/namespace (no-op for dialects without a schema concept).</summary>
public sealed record CreateSchemaOperation(string Schema) : MigrationOperation
{
    /// <inheritdoc />
    public override bool IsDestructive => false;
}

/// <summary>Create a whole new table from its snapshot.</summary>
public sealed record CreateTableOperation(TableSnapshot Table) : MigrationOperation
{
    /// <inheritdoc />
    public override bool IsDestructive => false;
}

/// <summary>Drop a table (data loss).</summary>
public sealed record DropTableOperation(string? Schema, string Name) : MigrationOperation
{
    /// <inheritdoc cref="TableSnapshot.IsNameExplicit" />
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsNameExplicit { get; init; }

    /// <inheritdoc />
    public override bool IsDestructive => true;
}

/// <summary>Add a column to an existing table.</summary>
public sealed record AddColumnOperation(string? Schema, string Table, ColumnSnapshot Column)
    : MigrationOperation
{
    /// <inheritdoc cref="TableSnapshot.IsNameExplicit" />
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsNameExplicit { get; init; }

    /// <inheritdoc />
    public override bool IsDestructive => false;
}

/// <summary>Change or, with a null <paramref name="Default"/>, remove the default of a column.</summary>
public sealed record SetDefaultOperation(
    string? Schema,
    string Table,
    string Column,
    string? Default
) : MigrationOperation
{
    /// <inheritdoc cref="TableSnapshot.IsNameExplicit" />
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsNameExplicit { get; init; }

    /// <inheritdoc />
    public override bool IsDestructive => false;
}

/// <summary>Drop a column from an existing table (data loss).</summary>
public sealed record DropColumnOperation(string? Schema, string Table, string Column)
    : MigrationOperation
{
    /// <inheritdoc cref="TableSnapshot.IsNameExplicit" />
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsNameExplicit { get; init; }

    /// <inheritdoc />
    public override bool IsDestructive => true;
}

/// <summary>Add a table-level constraint.</summary>
public sealed record AddConstraintOperation(
    string? Schema,
    string Table,
    ConstraintSnapshot Constraint
) : MigrationOperation
{
    /// <inheritdoc cref="TableSnapshot.IsNameExplicit" />
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsNameExplicit { get; init; }

    /// <summary>
    /// Whether the constraint is a unique one that repeated another over the same columns until now. PostgreSQL may
    /// have kept both, so it is added only where the database has no constraint of that name.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsRepeatedUnique { get; init; }

    /// <inheritdoc />
    public override bool IsDestructive => false;
}

/// <summary>Drop a named table-level constraint (may invalidate data expectations).</summary>
public sealed record DropConstraintOperation(string? Schema, string Table, string ConstraintName)
    : MigrationOperation
{
    /// <inheritdoc cref="TableSnapshot.IsNameExplicit" />
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsNameExplicit { get; init; }

    /// <summary>
    /// Whether the constraint is the primary key of the table, which is then dropped whatever the database calls it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsPrimaryKey { get; init; }

    /// <summary>
    /// Whether the constraint is a unique one that repeats another over the same columns. PostgreSQL may have kept one
    /// for the two, so it is dropped only where the database has a unique constraint of that name, and nothing the
    /// schema asks for is lost with it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsRepeatedUnique { get; init; }

    /// <inheritdoc />
    public override bool IsDestructive => !IsRepeatedUnique;
}

/// <summary>
/// Give a table-level constraint another name. It keeps what it has checked, so nothing is lost.
/// </summary>
public sealed record RenameConstraintOperation(
    string? Schema,
    string Table,
    string ConstraintName,
    string NewName
) : MigrationOperation
{
    /// <inheritdoc cref="TableSnapshot.IsNameExplicit" />
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsNameExplicit { get; init; }

    /// <inheritdoc cref="DropConstraintOperation.IsPrimaryKey" />
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsPrimaryKey { get; init; }

    /// <inheritdoc />
    public override bool IsDestructive => false;
}

/// <summary>
/// A schema change the differ could not safely express as an executable operation (e.g. a column type
/// change). Carried for reporting to the developer — it is NOT applied and never written as DDL.
/// </summary>
public sealed record UnsupportedChange(string Description);

/// <summary>
/// The result of diffing two snapshots: the executable operations plus any unsupported changes that
/// need manual handling.
/// </summary>
/// <param name="Operations">The neutral operations to apply, in order.</param>
/// <param name="Unsupported">Changes that could not be expressed and need manual handling.</param>
public sealed record SchemaDiff(
    IReadOnlyList<MigrationOperation> Operations,
    IReadOnlyList<UnsupportedChange> Unsupported
)
{
    /// <summary>Whether any operation is destructive.</summary>
    public bool IsDestructive
    {
        get
        {
            foreach (var op in Operations)
            {
                if (op.IsDestructive)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Whether the diff has no operations (no schema change to capture).</summary>
    public bool IsEmpty => Operations.Count == 0;
}
