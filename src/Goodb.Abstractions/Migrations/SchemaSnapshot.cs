using System.Collections.Generic;
using Goodb.Abstractions.Providers;

namespace Goodb.Abstractions.Migrations;

/// <summary>
/// A dialect-neutral capture of the declarative GoodbQL schema (014), which the generator emits and each assembly
/// registers. The tool reads the text of the schema files that it carries, to compare the project with its migrations.
/// Mirrors the generator's <c>ColumnDef</c>/<c>ConstraintDef</c> shape so emission is a direct projection.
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
    /// with the migrations.
    /// </summary>
    public IReadOnlyList<SchemaSource> Sources { get; init; } = [];

    /// <summary>
    /// The extensions of PostgreSQL that the schema declares (043), which belong to the database and not to a module.
    /// </summary>
    public IReadOnlyList<ExtensionSnapshot> Extensions { get; init; } = [];
}

/// <summary>An extension of PostgreSQL that a schema declares (043).</summary>
/// <param name="Name">Its name, as the database has it.</param>
/// <param name="Schema">The database schema of its objects.</param>
public sealed record ExtensionSnapshot(string Name, string Schema);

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
    /// schemas.
    /// </summary>
    public bool IsNameExplicit { get; init; }

    /// <summary>
    /// The entity that the table holds, as <c>module.Entity</c>.
    /// </summary>
    public string? Entity { get; init; }
}

/// <summary>One column in a <see cref="TableSnapshot"/>.</summary>
/// <param name="Name">The resolved column name.</param>
/// <param name="DslType">The neutral GoodbQL value type (e.g. <c>String</c>, <c>Int</c>, <c>Uuid</c>).</param>
/// <param name="NotNull">Whether the column is NOT NULL.</param>
/// <param name="PrimaryKey">Whether the column is a single-column primary key.</param>
public sealed record ColumnSnapshot(string Name, string DslType, bool NotNull, bool PrimaryKey)
{
    /// <summary>
    /// Whether the database fills the column at the insert (029).
    /// </summary>
    public bool IsGenerated { get; init; }

    /// <summary>
    /// The member of the entity that the column holds, a value or a to-one reference.
    /// </summary>
    public string? Member { get; init; }

    /// <summary>
    /// The type of the column in PostgreSQL when it is not that of <see cref="DslType"/> (044), as it is written in SQL.
    /// </summary>
    public string? ColumnType { get; init; }
}

/// <summary>The kind of a table-level constraint in a snapshot.</summary>
public enum ConstraintSnapshotKind
{
    /// <summary>A (possibly composite) primary key.</summary>
    PrimaryKey,

    /// <summary>A (possibly composite) unique constraint.</summary>
    Unique,

    /// <summary>
    /// A CHECK constraint: a condition of GoodbQL as neutral SQL, or the SQL that the schema writes (061).
    /// </summary>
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
/// <param name="Name">The deterministic / pinned constraint name.</param>
/// <param name="Columns">The columns the constraint spans (for primary key / unique / foreign key).</param>
/// <param name="CheckSql">
/// The condition of a <see cref="ConstraintSnapshotKind.Check"/>, or the pattern of a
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
    /// What a <see cref="ConstraintSnapshotKind.ForeignKey"/> refers to; <see langword="null"/> for the other kinds.
    /// </summary>
    public ForeignKeyTarget? References { get; init; }

    /// <summary>
    /// The one database that holds it (061); <see langword="null"/> when every one does. Two constraints of a table have
    /// one name when each is of another database.
    /// </summary>
    public DialectId? Database { get; init; }
}

/// <summary>The columns a foreign key refers to.</summary>
/// <param name="Schema">The schema of the referenced table, or <see langword="null"/> when there is none.</param>
/// <param name="Table">The referenced table.</param>
/// <param name="Columns">The referenced columns, in the order of the key (several for a composite one, 040).</param>
public sealed record ForeignKeyTarget(string? Schema, string Table, IReadOnlyList<string> Columns)
{
    /// <inheritdoc cref="TableSnapshot.IsNameExplicit" />
    public bool IsNameExplicit { get; init; }
}
