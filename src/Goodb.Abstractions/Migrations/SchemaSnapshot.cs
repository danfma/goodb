using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Goodb.Abstractions.Migrations;

/// <summary>
/// A dialect-neutral capture of the declarative GoodbQL schema at a point in the migration chain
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
)
{
    /// <summary>
    /// The text of the <c>.goql</c> files that the schema was read from (031), so that the compiled project can be compared
    /// with the migrations. Never part of a migration artifact, whose content hash it would change.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<SchemaSource> Sources { get; init; } = [];
}

/// <summary>One <c>.goql</c> file of a project, as it was built.</summary>
/// <param name="Path">
/// Where the file is from the folder of its project, with <c>/</c>. A file from outside of that folder has the folders of
/// its <c>Link</c>, or its name alone. Two assemblies may give one path.
/// </param>
/// <param name="Text">The text of the file.</param>
/// <param name="NamingConvention">
/// The naming convention it was built under: <c>snake_case</c> or <c>verbatim</c>. It is said of each file, since the
/// assemblies that add up may disagree.
/// </param>
public sealed record SchemaSource(string Path, string Text, string NamingConvention);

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
)
{
    /// <summary>
    /// Whether <c>@table</c> gave <see cref="Name"/>, which is then the whole name of the table on a dialect without
    /// schemas. Left out of migration artifacts when not, so those written before 027 keep their content hash.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsNameExplicit { get; init; }

    /// <summary>
    /// The entity that the table holds, as <c>module.Entity</c>, so that entities that exchange their tables are told
    /// apart from ones that did not change. <see langword="null"/> in a migration written before it was recorded, and
    /// then left out of the artifact, which keeps its content hash.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Entity { get; init; }
}

/// <summary>One column in a <see cref="TableSnapshot"/>.</summary>
/// <param name="Name">The resolved column name.</param>
/// <param name="DslType">The neutral GoodbQL value type (e.g. <c>String</c>, <c>Int</c>, <c>Uuid</c>).</param>
/// <param name="NotNull">Whether the column is NOT NULL.</param>
/// <param name="PrimaryKey">Whether the column is a single-column primary key.</param>
/// <param name="Default">
/// An optional literal DEFAULT expression, or <see langword="null"/>. It is written as PostgreSQL reads it (<c>now()</c>,
/// <c>DATE '…'</c>); the SQLite renderers rewrite what SQLite does not read.
/// </param>
public sealed record ColumnSnapshot(
    string Name,
    string DslType,
    bool NotNull,
    bool PrimaryKey,
    string? Default
)
{
    /// <summary>
    /// Whether the database fills the column at the insert (029). Left out of migration artifacts when not, so those
    /// written before keep their content hash.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsGenerated { get; init; }

    /// <summary>
    /// The member of the entity that the column holds, a value or a to-one reference, so that a column that passes to
    /// another member is told apart from one that did not change. <see langword="null"/> in a migration written before
    /// it was recorded, and then left out of the artifact, which keeps its content hash.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Member { get; init; }

    /// <summary>
    /// The type of the column in PostgreSQL when it is not that of <see cref="DslType"/> (044), as it is written in SQL.
    /// Left out of migration artifacts when not, so those written before keep their content hash.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ColumnType { get; init; }
}

/// <summary>The kind of a table-level constraint in a snapshot.</summary>
public enum ConstraintSnapshotKind
{
    /// <summary>A (possibly composite) primary key.</summary>
    PrimaryKey,

    /// <summary>A (possibly composite) unique constraint.</summary>
    Unique,

    /// <summary>A CHECK constraint carrying a dialect-neutral boolean expression.</summary>
    Check,

    /// <summary>A foreign key over one column (024), or over those of a composite key (040).</summary>
    ForeignKey,

    /// <summary>
    /// A regular expression one column has to match, which each dialect renders its own way or cannot enforce.
    /// </summary>
    Regex,
}

/// <summary>One table-level constraint in a <see cref="TableSnapshot"/>.</summary>
/// <param name="Kind">The constraint kind.</param>
/// <param name="Name">The deterministic / pinned constraint name (used to render DROP CONSTRAINT).</param>
/// <param name="Columns">The columns the constraint spans (for primary key / unique / foreign key).</param>
/// <param name="CheckSql">
/// The neutral CHECK expression of a <see cref="ConstraintSnapshotKind.Check"/>, or the pattern of a
/// <see cref="ConstraintSnapshotKind.Regex"/>.
/// </param>
public sealed record ConstraintSnapshot(
    ConstraintSnapshotKind Kind,
    string Name,
    IReadOnlyList<string> Columns,
    string? CheckSql
)
{
    /// <summary>
    /// What a <see cref="ConstraintSnapshotKind.ForeignKey"/> refers to; <see langword="null"/> for the other kinds,
    /// and then left out of migration artifacts, so those written before 024 keep their content hash.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ForeignKeyTarget? References { get; init; }

    /// <summary>
    /// What SQLite reads in place of <see cref="CheckSql"/>, where rewriting that cannot give it; otherwise
    /// <see langword="null"/>, and then left out of migration artifacts. It is not final SQL: the SQLite renderer
    /// rewrites its date and time literals as it does those of <see cref="CheckSql"/>. Two constraints are the same
    /// whatever it says.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SqliteCheckSql { get; init; }
}

/// <summary>The columns a foreign key refers to.</summary>
/// <param name="Schema">The schema of the referenced table, or <see langword="null"/> when there is none.</param>
/// <param name="Table">The referenced table.</param>
/// <param name="Column">The referenced column, the first one of a composite key.</param>
public sealed record ForeignKeyTarget(string? Schema, string Table, string Column)
{
    /// <summary>
    /// The other referenced columns of a composite key, in the order of the key; <see langword="null"/> for a key of
    /// one column, and then left out of migration artifacts, so those written before 040 keep their content hash.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? MoreColumns { get; init; }

    /// <summary>Every referenced column, in the order of the key.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Columns =>
        MoreColumns is null ? [Column] : [Column, .. MoreColumns];

    /// <inheritdoc cref="TableSnapshot.IsNameExplicit" />
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsNameExplicit { get; init; }

    /// <summary>Whether it is the same target, column by column.</summary>
    public bool Equals(ForeignKeyTarget? other) =>
        other is not null
        && Schema == other.Schema
        && Table == other.Table
        && IsNameExplicit == other.IsNameExplicit
        && Columns.SequenceEqual(other.Columns, StringComparer.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Schema, Table, Column, IsNameExplicit);
}
