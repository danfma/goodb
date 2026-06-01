using System.Collections.Generic;

namespace Dormant.Abstractions.Migrations;

/// <summary>
/// A dialect-neutral capture of the declarative DormantQL schema at a point in the migration chain
/// (Feature 014). It is the "model" side of the model-to-model diff: the generator emits the current
/// snapshot; each migration embeds the snapshot after its change as the next diff's "before". Mirrors
/// the generator's <c>ColumnDef</c>/<c>ConstraintDef</c> shape so emission is a direct projection.
/// Structural equality is established by canonical serialization / content hashing, not record Equals.
/// </summary>
/// <param name="SchemaVersion">The format version of the snapshot itself (a compatibility surface).</param>
/// <param name="Schemas">Distinct module/database schema names (ordered, stable).</param>
/// <param name="Tables">The tables (ordered, stable).</param>
public sealed record SchemaSnapshot(
    int SchemaVersion,
    IReadOnlyList<string> Schemas,
    IReadOnlyList<TableSnapshot> Tables
);

/// <summary>One table in a <see cref="SchemaSnapshot"/>, with resolved database names.</summary>
/// <param name="Schema">The schema/module name, or <see langword="null"/> when the dialect has none.</param>
/// <param name="Name">The resolved table name.</param>
/// <param name="Columns">The value columns (ordered).</param>
/// <param name="Constraints">The table-level constraints (ordered).</param>
public sealed record TableSnapshot(
    string? Schema,
    string Name,
    IReadOnlyList<ColumnSnapshot> Columns,
    IReadOnlyList<ConstraintSnapshot> Constraints
);

/// <summary>One column in a <see cref="TableSnapshot"/>.</summary>
/// <param name="Name">The resolved column name.</param>
/// <param name="DslType">The neutral DormantQL value type (e.g. <c>String</c>, <c>Int</c>, <c>Uuid</c>).</param>
/// <param name="NotNull">Whether the column is NOT NULL.</param>
/// <param name="PrimaryKey">Whether the column is a single-column primary key.</param>
/// <param name="Default">An optional literal DEFAULT expression, or <see langword="null"/>.</param>
public sealed record ColumnSnapshot(
    string Name,
    string DslType,
    bool NotNull,
    bool PrimaryKey,
    string? Default
);

/// <summary>The kind of a table-level constraint in a snapshot.</summary>
public enum ConstraintSnapshotKind
{
    /// <summary>A (possibly composite) primary key.</summary>
    PrimaryKey,

    /// <summary>A (possibly composite) unique constraint.</summary>
    Unique,

    /// <summary>A CHECK constraint carrying a dialect-neutral boolean expression.</summary>
    Check,
}

/// <summary>One table-level constraint in a <see cref="TableSnapshot"/>.</summary>
/// <param name="Kind">The constraint kind.</param>
/// <param name="Name">The deterministic / pinned constraint name (used to render DROP CONSTRAINT).</param>
/// <param name="Columns">The columns the constraint spans (for primary key / unique).</param>
/// <param name="CheckSql">The neutral CHECK expression (only for <see cref="ConstraintSnapshotKind.Check"/>).</param>
public sealed record ConstraintSnapshot(
    ConstraintSnapshotKind Kind,
    string Name,
    IReadOnlyList<string> Columns,
    string? CheckSql
);
