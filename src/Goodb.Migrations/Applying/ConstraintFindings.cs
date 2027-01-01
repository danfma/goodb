using Goodb.Migrations.Translation;

namespace Goodb.Migrations.Applying;

/// <summary>A primary key or unique constraint read from a database catalog.</summary>
/// <param name="Name">Its name in the database, or <see langword="null"/> when unnamed.</param>
/// <param name="Columns">Its key columns, in order.</param>
/// <param name="IsValid">Whether the database has validated existing rows against it.</param>
internal sealed record FoundKeyConstraint(
    string? Name,
    IReadOnlyList<string> Columns,
    bool IsValid = true
)
{
    /// <summary>
    /// Whether it is <c>DEFERRABLE</c>, whatever its <c>INITIALLY</c> says. Read from PostgreSQL alone: SQLite defers no key
    /// but a foreign one.
    /// </summary>
    public bool IsDeferrable { get; init; }
}

/// <summary>A named check constraint read from a database catalog.</summary>
/// <param name="Name">Its name in the database.</param>
/// <param name="IsValid">Whether the database has validated existing rows against it.</param>
internal sealed record FoundCheck(string Name, bool IsValid = true)
{
    /// <summary>The columns that its condition reads, in no order; none where the database does not tell them.</summary>
    public IReadOnlyList<string> Columns { get; init; } = [];
}

/// <summary>All constraints read from a database catalog for one table.</summary>
internal sealed record FoundTableConstraints(
    FoundKeyConstraint? PrimaryKey,
    IReadOnlyList<FoundKeyConstraint> Uniques,
    IReadOnlyList<FoundCheck> Checks,
    IReadOnlyList<FoundForeignKey> ForeignKeys
)
{
    public static FoundTableConstraints Empty { get; } = new(null, [], [], []);

    /// <summary>
    /// The unique indexes of a table that is to have a unique constraint, and what holds the name of one. None on SQLite,
    /// where a unique index is taken for the constraint and the two share no names.
    /// </summary>
    public IReadOnlyList<FoundNamedRelation> Relations { get; init; } = [];
}

/// <summary>Pairs one expected table from the replayed migrations with the constraints read from the catalog.</summary>
internal sealed record InspectedTable(PhysicalTable Table, FoundTableConstraints Actual);

/// <summary>
/// Compares the constraints declared by the applied migrations with those present in the database.
/// </summary>
/// <param name="Missing">
/// Constraints declared by the schema that the database lacks, or has as deferrable ones (<c>ORM645</c>).
/// </param>
/// <param name="Warnings">Constraints that exist in PostgreSQL as <c>NOT VALID</c>.</param>
internal sealed record ConstraintReview(
    IReadOnlyList<string> Missing,
    IReadOnlyList<string> Warnings
)
{
    public static ConstraintReview Empty { get; } = new([], []);

    public IReadOnlyList<string> Notes => [.. Missing, .. Warnings];
}

/// <summary>
/// Combined result of reading a database catalog once for both missing/unvalidated constraints (<c>ORM645</c>)
/// and foreign key delete-rule / referenced-key mismatches (<c>ORM598</c>).
/// </summary>
internal sealed record ConstraintCatalogReview(
    ConstraintReview Constraints,
    ForeignKeyReview ForeignKeys
)
{
    public static ConstraintCatalogReview Empty { get; } =
        new(ConstraintReview.Empty, ForeignKeyReview.Empty);
}
