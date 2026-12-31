namespace Goodb.Migrations.Applying;

/// <summary>An index of a table, as the catalog of a database describes it.</summary>
/// <param name="IsUnique">Whether no two rows that are in it share the key.</param>
/// <param name="Method">The access method, or null for a database that has one alone.</param>
/// <param name="Key">The columns of the key in order.</param>
/// <param name="Included">The columns that it carries beside the key.</param>
/// <param name="HasCondition">Whether it holds some rows only. What the condition says is not read.</param>
internal sealed record FoundIndex(
    bool IsUnique,
    string? Method,
    IReadOnlyList<KeyColumn> Key,
    IReadOnlyList<string> Included,
    bool HasCondition
)
{
    /// <summary>Whether it is <c>NULLS NOT DISTINCT</c>, which SQLite does not have.</summary>
    public bool IsNullsNotDistinct { get; init; }

    /// <summary>Whether the database uses it: a build that failed leaves one that it does not.</summary>
    public bool IsValid { get; init; } = true;

    /// <summary>
    /// Whether it is that of a <c>DEFERRABLE</c> constraint, which PostgreSQL does not check as each row is written.
    /// </summary>
    public bool IsDeferrable { get; init; }
}
